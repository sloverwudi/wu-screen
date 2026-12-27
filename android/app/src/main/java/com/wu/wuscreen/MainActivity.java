package com.wu.wuscreen;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.content.pm.ActivityInfo;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.os.VibrationEffect;
import android.os.Vibrator;
import android.util.Log;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputMethodManager;
import android.widget.Button;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import org.json.JSONObject;

import java.io.BufferedInputStream;
import java.io.DataInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * 无线副屏：
 *  1) 监听 UDP 47800 自动发现同一 WiFi 下的电脑（也可手动输入 IP）
 *  2) 连接电脑的视频端口 47801，全屏显示 JPEG 帧流
 *  3) 连接控制端口 47802，把触摸/键盘指令发回电脑操作鼠标键盘
 */
public class MainActivity extends Activity implements VideoView.TouchListener {

    private static final String TAG = "WuScreen";
    private static final int DISCOVERY_PORT = 47800;
    private static final int DEFAULT_VIDEO_PORT = 47801;
    private static final int DEFAULT_CTRL_PORT = 47802;
    private static final double TRACKPAD_GAIN = 1.5;
    private static final long DEVICE_TTL_MS = 6000;

    // 画质档位：自动 / 流畅 / 均衡 / 清晰
    private static final String[] QUALITY_LABELS = {"画质：自动", "画质：流畅", "画质：均衡", "画质：清晰"};
    private static final int[] Q_W = {0, 960, 1280, 1600};
    private static final float[] Q_Q = {0f, 0.45f, 0.55f, 0.68f};
    private static final int[] Q_FPS = {0, 20, 25, 30};

    private static final String[][] KEY_DEFS = {
            {"Esc", "esc"}, {"Tab", "tab"}, {"Enter", "enter"}, {"⌫ 退格", "backspace"},
            {"Win", "win"}, {"Win+D", "win_d"}, {"Alt+Tab", "alt_tab"}, {"Alt+F4", "alt_f4"},
            {"Ctrl+C", "ctrl_c"}, {"Ctrl+V", "ctrl_v"}, {"Ctrl+A", "ctrl_a"}, {"Ctrl+Z", "ctrl_z"},
            {"Ctrl+S", "ctrl_s"}, {"↑", "up"}, {"↓", "down"}, {"←", "left"}, {"→", "right"}
    };

    private static final class Device {
        String name = "电脑";
        String ip = "";
        int videoPort = DEFAULT_VIDEO_PORT;
        int ctrlPort = DEFAULT_CTRL_PORT;
        int screenW, screenH;
        long lastSeen;
    }

    // 视图
    private VideoView videoView;
    private View connectPanel, sessionLayer, toolbar;
    private TextView statusText, hudInfo;
    private LinearLayout deviceList, toolsRow, keysRow;
    private EditText ipInput;
    private Button btnMouseMode, btnFit, btnQuality;
    private View fab;

    // 发现
    private final Map<String, Device> devices = new LinkedHashMap<>();
    private volatile boolean discovering = true;
    private volatile DatagramSocket discoverySocket;
    private WifiManager.MulticastLock multicastLock;
    private String lastDeviceSig = "";
    private String statusOverride;
    private long statusOverrideUntil;

    // 手势
    private final GestureEngine engine = new GestureEngine();
    private final Handler ui = new Handler(Looper.getMainLooper());

    private int qualityIdx = 0;
    private volatile Session session;

    private final Runnable hideToolbarRunnable = () -> {
        if (toolbar != null) toolbar.setVisibility(View.GONE);
    };

    // ===================================================================== 生命周期

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        requestWindowFeature(Window.FEATURE_NO_TITLE);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        if (Build.VERSION.SDK_INT >= 28) {
            WindowManager.LayoutParams lp = getWindow().getAttributes();
            lp.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES;
            getWindow().setAttributes(lp);
        }
        setContentView(R.layout.activity_main);
        hideSystemBars();

        videoView = findViewById(R.id.videoView);
        connectPanel = findViewById(R.id.connectPanel);
        sessionLayer = findViewById(R.id.sessionLayer);
        toolbar = findViewById(R.id.toolbar);
        toolsRow = findViewById(R.id.toolsRow);
        keysRow = findViewById(R.id.keysRow);
        deviceList = findViewById(R.id.deviceList);
        statusText = findViewById(R.id.statusText);
        hudInfo = findViewById(R.id.hudInfo);
        ipInput = findViewById(R.id.ipInput);
        fab = findViewById(R.id.fab);

        engine.setSink(sink);
        videoView.setTouchListener(this);

        buildToolbar();
        fab.setOnClickListener(v -> toggleToolbar());

        Button connectBtn = findViewById(R.id.connectBtn);
        connectBtn.setOnClickListener(v -> connectFromInput());
        ipInput.setOnEditorActionListener((v, actionId, event) -> {
            if (actionId == EditorInfo.IME_ACTION_GO || actionId == EditorInfo.IME_ACTION_DONE || actionId == EditorInfo.IME_ACTION_SEND) {
                connectFromInput();
                return true;
            }
            return false;
        });

        acquireMulticastLock();
        startDiscovery();
        updateToolLabels();
    }

    @Override
    public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (hasFocus) hideSystemBars();
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        discovering = false;
        DatagramSocket ds = discoverySocket;
        if (ds != null) ds.close();
        Session s = session;
        if (s != null) s.close();
        session = null;
        ui.removeCallbacksAndMessages(null);
        try {
            if (multicastLock != null && multicastLock.isHeld()) multicastLock.release();
        } catch (Exception ignored) {}
    }

    @Override
    public void onBackPressed() {
        Session s = session;
        if (s != null) {
            disconnect("已断开连接");
        } else {
            super.onBackPressed();
        }
    }

    private void hideSystemBars() {
        Window w = getWindow();
        if (Build.VERSION.SDK_INT >= 30) {
            w.setDecorFitsSystemWindows(false);
            WindowInsetsController c = w.getInsetsController();
            if (c != null) {
                c.hide(WindowInsets.Type.systemBars());
                c.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
            }
        } else {
            w.getDecorView().setSystemUiVisibility(
                    View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                            | View.SYSTEM_UI_FLAG_FULLSCREEN
                            | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                            | View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                            | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                            | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION);
        }
    }

    // ===================================================================== 发现（UDP 广播）

    private void acquireMulticastLock() {
        try {
            WifiManager wm = (WifiManager) getApplicationContext().getSystemService(Context.WIFI_SERVICE);
            if (wm != null) {
                multicastLock = wm.createMulticastLock("wuscreen");
                multicastLock.setReferenceCounted(false);
                multicastLock.acquire();
            }
        } catch (Exception e) {
            Log.w(TAG, "multicast lock failed", e);
        }
    }

    private void startDiscovery() {
        Thread t = new Thread(() -> {
            DatagramSocket ds = null;
            try {
                ds = new DatagramSocket(null);
                ds.setReuseAddress(true);
                ds.bind(new InetSocketAddress(DISCOVERY_PORT));
                ds.setSoTimeout(1000);
                discoverySocket = ds;
                byte[] buf = new byte[2048];
                while (discovering) {
                    try {
                        DatagramPacket p = new DatagramPacket(buf, buf.length);
                        ds.receive(p);
                        String text = new String(p.getData(), 0, p.getLength(), StandardCharsets.UTF_8);
                        JSONObject j = new JSONObject(text);
                        if (!"wuscreen".equals(j.optString("svc"))) continue;
                        final Device d = new Device();
                        d.name = j.optString("name", "电脑");
                        String ip = j.optString("ip", "");
                        if (ip.isEmpty()) ip = p.getAddress().getHostAddress();
                        d.ip = ip;
                        d.videoPort = j.optInt("video", DEFAULT_VIDEO_PORT);
                        d.ctrlPort = j.optInt("ctrl", DEFAULT_CTRL_PORT);
                        d.screenW = j.optInt("w", 0);
                        d.screenH = j.optInt("h", 0);
                        d.lastSeen = SystemClock.uptimeMillis();
                        ui.post(() -> onDeviceSeen(d));
                    } catch (SocketTimeoutException te) {
                        ui.post(this::refreshDeviceList);
                    } catch (Exception e) {
                        // 非法包，忽略
                    }
                }
            } catch (Exception e) {
                Log.w(TAG, "discovery stopped", e);
            } finally {
                if (ds != null) ds.close();
            }
        }, "discovery");
        t.setDaemon(true);
        t.start();
    }

    private void onDeviceSeen(Device d) {
        Device old = devices.get(d.ip);
        if (old != null && old.lastSeen > d.lastSeen) return;
        devices.put(d.ip, d);
        refreshDeviceList();
    }

    private void refreshDeviceList() {
        if (session != null) return;
        long now = SystemClock.uptimeMillis();
        List<Device> list = new ArrayList<>();
        for (Device d : devices.values()) {
            if (now - d.lastSeen <= DEVICE_TTL_MS) list.add(d);
        }
        Collections.sort(list, (a, b) -> a.ip.compareTo(b.ip));
        StringBuilder sig = new StringBuilder();
        for (Device d : list) sig.append(d.ip).append('|').append(d.name).append('|').append(d.screenW).append(';');
        String sigStr = sig.toString();
        if (!sigStr.equals(lastDeviceSig)) {
            lastDeviceSig = sigStr;
            deviceList.removeAllViews();
            int padH = dp(16), padV = dp(12);
            for (Device d : list) {
                Button b = new Button(this);
                b.setAllCaps(false);
                String sub = d.ip + (d.screenW > 0 ? "  ·  电脑屏幕 " + d.screenW + "×" + d.screenH : "");
                b.setText(d.name + "\n" + sub);
                b.setTextSize(TypedValue.COMPLEX_UNIT_SP, 15);
                b.setTextColor(0xFFE8EEF7);
                b.setBackgroundResource(R.drawable.bg_device);
                b.setGravity(Gravity.CENTER_VERTICAL | Gravity.START);
                b.setPadding(padH, padV, padH, padV);
                b.setLineSpacing(0, 1.15f);
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                lp.bottomMargin = dp(8);
                b.setLayoutParams(lp);
                b.setOnClickListener(v -> startConnect(d));
                deviceList.addView(b);
            }
        }
        String st;
        if (statusOverride != null && now < statusOverrideUntil) {
            st = statusOverride;
        } else {
            statusOverride = null;
            st = list.isEmpty() ? "正在搜索同一 WiFi 下的电脑…" : "发现 " + list.size() + " 台电脑，点击连接";
        }
        if (!st.contentEquals(statusText.getText())) statusText.setText(st);
    }

    private void connectFromInput() {
        String ip = ipInput.getText().toString().trim();
        if (!ip.matches("\\d{1,3}(\\.\\d{1,3}){3}")) {
            Toast.makeText(this, "请输入正确的电脑 IP，例如 192.168.1.31", Toast.LENGTH_SHORT).show();
            return;
        }
        hideKeyboard();
        Device d = devices.get(ip);
        if (d == null) {
            d = new Device();
            d.ip = ip;
            d.name = ip;
        }
        startConnect(d);
    }

    private void hideKeyboard() {
        try {
            InputMethodManager imm = (InputMethodManager) getSystemService(Context.INPUT_METHOD_SERVICE);
            if (imm != null) imm.hideSoftInputFromWindow(ipInput.getWindowToken(), 0);
            ipInput.clearFocus();
        } catch (Exception ignored) {}
    }

    // ===================================================================== 会话管理

    private void startConnect(Device d) {
        hideKeyboard();
        // 电脑桌面是横向的：一连接就锁定横屏，画面才能铺满、看得清
        try { setRequestedOrientation(ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE); } catch (Exception ignored) {}
        Session old = session;
        if (old != null) old.close();
        final Session s = new Session(d);
        session = s;
        lastDeviceSig = "";
        connectPanel.setVisibility(View.GONE);
        sessionLayer.setVisibility(View.VISIBLE);
        toolbar.setVisibility(View.GONE);
        hudInfo.setText("正在连接 " + d.name + " …");
        engine.cancel();
        videoView.setFillMode(videoView.isFillMode());
        s.start();
    }

    private void disconnect(String message) {
        Session s = session;
        session = null;
        if (s != null) s.close();
        engine.cancel();
        videoView.clear();
        enterConnectPage(message, 3500);
    }

    private void onSessionLost(Session s, String message) {
        if (session != s) return;
        session = null;
        s.close();
        engine.cancel();
        videoView.clear();
        enterConnectPage(message, 5000);
    }

    private void enterConnectPage(String message, long overrideMs) {
        // 回到设备列表页时恢复竖屏
        try { setRequestedOrientation(ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED); } catch (Exception ignored) {}
        toolbar.setVisibility(View.GONE);
        ui.removeCallbacks(hideToolbarRunnable);
        sessionLayer.setVisibility(View.GONE);
        connectPanel.setVisibility(View.VISIBLE);
        statusOverride = message;
        statusOverrideUntil = SystemClock.uptimeMillis() + overrideMs;
        lastDeviceSig = "";
        statusText.setText(message);
        refreshDeviceList();
    }

    private final class Session {
        final Device dev;
        volatile boolean running = true;
        volatile Socket videoSock, ctrlSock;
        volatile OutputStream ctrlOut;
        volatile int videoGen = 0;
        final ExecutorService ctrlQueue = Executors.newSingleThreadExecutor();

        Session(Device d) { this.dev = d; }

        void start() {
            Thread ct = new Thread(this::connectCtrl, "ctrl-connect");
            ct.setDaemon(true);
            ct.start();
            reconnectVideo();
        }

        void reconnectVideo() {
            final int gen = ++videoGen;
            closeQuietly(videoSock);
            videoSock = null;
            Thread t = new Thread(() -> videoLoop(gen), "video");
            t.setDaemon(true);
            t.start();
        }

        void connectCtrl() {
            try {
                Socket s = new Socket();
                s.connect(new InetSocketAddress(dev.ip, dev.ctrlPort), 4000);
                s.setTcpNoDelay(true);
                if (!running) { closeQuietly(s); return; }
                ctrlSock = s;
                ctrlOut = s.getOutputStream();
                sendCtrl("{\"t\":\"ping\"}");
            } catch (Exception e) {
                Log.w(TAG, "ctrl connect failed", e);
                if (running) {
                    ui.post(() -> {
                        if (session == this) {
                            Toast.makeText(MainActivity.this, "控制通道没连上：只能看画面，不能操作", Toast.LENGTH_LONG).show();
                        }
                    });
                }
            }
        }

        void sendCtrl(String json) {
            if (!running) return;
            try {
                ctrlQueue.execute(() -> {
                    try {
                        OutputStream o = ctrlOut;
                        Socket s = ctrlSock;
                        if (o != null && s != null && !s.isClosed()) {
                            o.write((json + "\n").getBytes(StandardCharsets.UTF_8));
                            o.flush();
                        }
                    } catch (IOException ignored) {}
                });
            } catch (Exception ignored) {
                // 队列已关闭（会话结束）
            }
        }

        private void videoLoop(int gen) {
            Socket s = null;
            try {
                s = new Socket();
                s.connect(new InetSocketAddress(dev.ip, dev.videoPort), 4000);
                s.setTcpNoDelay(true);
                s.setReceiveBufferSize(1 << 20);
                if (gen != videoGen || !running) {
                    closeQuietly(s);
                    return;
                }
                JSONObject hello = new JSONObject();
                hello.put("name", (Build.MANUFACTURER + " " + Build.MODEL).trim());
                hello.put("pw", Q_W[qualityIdx]);
                hello.put("q", Q_Q[qualityIdx]);
                hello.put("fps", Q_FPS[qualityIdx]);
                OutputStream os = s.getOutputStream();
                os.write((hello.toString() + "\n").getBytes(StandardCharsets.UTF_8));
                os.flush();
                videoSock = s;

                DataInputStream in = new DataInputStream(new BufferedInputStream(s.getInputStream(), 1 << 20));
                BitmapFactory.Options opts = new BitmapFactory.Options();
                opts.inPreferredConfig = Bitmap.Config.RGB_565; // 减半内存、加快解码，桌面文字依然清晰
                long statStart = SystemClock.uptimeMillis();
                int statFrames = 0;
                long statBytes = 0;
                int lastW = 0, lastH = 0;
                while (running && gen == videoGen) {
                    int len = in.readInt();
                    in.readInt(); // seq
                    if (len <= 0 || len > 32 * 1024 * 1024) throw new IOException("bad frame length " + len);
                    byte[] buf = new byte[len];
                    in.readFully(buf);
                    Bitmap bmp = BitmapFactory.decodeByteArray(buf, 0, len, opts);
                    if (bmp == null) continue;
                    lastW = bmp.getWidth();
                    lastH = bmp.getHeight();
                    videoView.postFrame(bmp);
                    statFrames++;
                    statBytes += len;
                    long now = SystemClock.uptimeMillis();
                    if (now - statStart >= 1000) {
                        double sec = (now - statStart) / 1000.0;
                        final double f = statFrames / sec;
                        final double mbps = statBytes * 8.0 / 1_000_000.0 / sec;
                        final int w = lastW, h = lastH;
                        statStart = now;
                        statFrames = 0;
                        statBytes = 0;
                        ui.post(() -> {
                            if (session == this && running) {
                                hudInfo.setText(String.format(Locale.US, "%s · %d×%d · %.0f 帧/秒 · %.1f Mbps",
                                        dev.name, w, h, f, mbps));
                            }
                        });
                    }
                }
            } catch (Exception e) {
                if (running && gen == videoGen) {
                    Log.w(TAG, "video loop ended", e);
                    final String reason;
                    if (e instanceof SocketTimeoutException) reason = "连接电脑超时";
                    else if (e instanceof java.net.ConnectException) reason = "连不上电脑，请确认主机程序正在运行";
                    else if (e instanceof java.net.NoRouteToHostException) reason = "网络不通，请确认手机和电脑在同一个 WiFi";
                    else reason = "连接已断开";
                    ui.post(() -> onSessionLost(this, reason));
                }
            } finally {
                if (s != null) closeQuietly(s);
            }
        }

        void close() {
            running = false;
            videoGen++;
            closeQuietly(videoSock);
            closeQuietly(ctrlSock);
            videoSock = null;
            ctrlSock = null;
            ctrlOut = null;
            try { ctrlQueue.shutdownNow(); } catch (Exception ignored) {}
        }
    }

    private static void closeQuietly(Socket s) {
        if (s == null) return;
        try { s.close(); } catch (IOException ignored) {}
    }

    // ===================================================================== 触摸 → 手势 → 控制指令

    @Override
    public void onTouchDown(long t, double x, double y) { engine.down(t, x, y); }

    @Override
    public void onTouchMove(long t, double x, double y) { engine.move(t, x, y); }

    @Override
    public void onTouchMultiMove(long t, double midY) { engine.multiMove(t, midY); }

    @Override
    public void onTouchPointerDown(long t, double midY) { engine.pointerDown(t, midY); }

    @Override
    public void onTouchPointerUp(long t, int remaining) { engine.pointerUp(t, remaining); }

    @Override
    public void onTouchUp(long t) { engine.up(t); }

    @Override
    public void onTouchCancel() { engine.cancel(); }

    @Override
    public void onLongPressTimeout(long t) { engine.longPress(t); }

    private final GestureEngine.Sink sink = new GestureEngine.Sink() {
        @Override
        public void move(double x, double y) {
            Session s = session;
            if (s != null) s.sendCtrl("{\"t\":\"m\",\"a\":\"move\",\"x\":" + fmt(x, 4) + ",\"y\":" + fmt(y, 4) + "}");
        }

        @Override
        public void leftDown() {
            Session s = session;
            if (s != null) s.sendCtrl("{\"t\":\"m\",\"a\":\"down\"}");
        }

        @Override
        public void leftUp() {
            Session s = session;
            if (s != null) s.sendCtrl("{\"t\":\"m\",\"a\":\"up\"}");
        }

        @Override
        public void rightClick() {
            Session s = session;
            if (s != null) s.sendCtrl("{\"t\":\"click\",\"a\":\"right\"}");
            vibrate(30);
        }

        @Override
        public void wheel(int d) {
            Session s = session;
            if (s != null && d != 0) s.sendCtrl("{\"t\":\"w\",\"d\":" + d + "}");
        }

        @Override
        public void relMove(double dx, double dy) {
            Session s = session;
            if (s == null) return;
            double sw = s.dev.screenW > 0 ? s.dev.screenW : 1600;
            double sh = s.dev.screenH > 0 ? s.dev.screenH : 900;
            double px = dx * sw * TRACKPAD_GAIN;
            double py = dy * sh * TRACKPAD_GAIN;
            if (Math.abs(px) < 0.5 && Math.abs(py) < 0.5) return;
            s.sendCtrl("{\"t\":\"m\",\"a\":\"rmove\",\"dx\":" + fmt(px, 1) + ",\"dy\":" + fmt(py, 1) + "}");
        }
    };

    private void vibrate(int ms) {
        try {
            Vibrator v = (Vibrator) getSystemService(Context.VIBRATOR_SERVICE);
            if (v == null) return;
            if (Build.VERSION.SDK_INT >= 26) {
                v.vibrate(VibrationEffect.createOneShot(ms, 120));
            } else {
                v.vibrate(ms);
            }
        } catch (Exception ignored) {}
    }

    // ===================================================================== 工具栏 / 键盘

    private void buildToolbar() {
        addToolButton("⌨  键盘", v -> { scheduleHide(); showKeyboardDialog(); });
        btnMouseMode = addToolButton("鼠标：直接", v -> {
            engine.setMode(engine.getMode() == GestureEngine.MODE_DIRECT
                    ? GestureEngine.MODE_TRACKPAD : GestureEngine.MODE_DIRECT);
            updateToolLabels();
            scheduleHide();
            Toast.makeText(this, engine.getMode() == GestureEngine.MODE_DIRECT
                    ? "直接模式：点哪指哪，长按=右键，双指滑=滚轮"
                    : "触控板模式：滑动移鼠标，轻点=左键，双指轻点=右键", Toast.LENGTH_SHORT).show();
        });
        btnFit = addToolButton("显示：适应", v -> {
            videoView.setFillMode(!videoView.isFillMode());
            videoView.redrawLast();
            updateToolLabels();
            scheduleHide();
        });
        btnQuality = addToolButton(QUALITY_LABELS[0], v -> {
            qualityIdx = (qualityIdx + 1) % QUALITY_LABELS.length;
            updateToolLabels();
            scheduleHide();
            Session s = session;
            if (s != null) {
                hudInfo.setText("正在切换画质…");
                s.reconnectVideo();
            }
        });
        addToolButton("断开", v -> disconnect("已断开连接"));

        for (String[] k : KEY_DEFS) {
            addKeyButton(k[0], k[1]);
        }
    }

    private Button addToolButton(String text, View.OnClickListener l) {
        Button b = new Button(this);
        b.setAllCaps(false);
        b.setText(text);
        b.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        b.setTextColor(0xFFE8EEF7);
        b.setBackgroundResource(R.drawable.btn_tool);
        b.setPadding(dp(12), 0, dp(12), 0);
        b.setMinWidth(0);
        b.setMinimumWidth(0);
        b.setMinHeight(0);
        b.setMinimumHeight(0);
        b.setHeight(dp(36));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, dp(36));
        lp.rightMargin = dp(6);
        b.setLayoutParams(lp);
        b.setOnClickListener(l);
        toolsRow.addView(b);
        return b;
    }

    private void addKeyButton(String label, String key) {
        Button b = new Button(this);
        b.setAllCaps(false);
        b.setText(label);
        b.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12);
        b.setTextColor(0xFFD5E2F2);
        b.setBackgroundResource(R.drawable.btn_tool);
        b.setPadding(dp(10), 0, dp(10), 0);
        b.setMinWidth(0);
        b.setMinimumWidth(0);
        b.setMinHeight(0);
        b.setMinimumHeight(0);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, dp(34));
        lp.rightMargin = dp(5);
        b.setLayoutParams(lp);
        b.setOnClickListener(v -> {
            Session s = session;
            if (s != null) s.sendCtrl("{\"t\":\"k\",\"k\":\"" + key + "\"}");
            scheduleHide();
        });
        keysRow.addView(b);
    }

    private void updateToolLabels() {
        if (btnMouseMode != null) {
            btnMouseMode.setText(engine.getMode() == GestureEngine.MODE_DIRECT ? "鼠标：直接" : "鼠标：触控板");
        }
        if (btnFit != null) btnFit.setText(videoView.isFillMode() ? "显示：铺满" : "显示：适应");
        if (btnQuality != null) btnQuality.setText(QUALITY_LABELS[qualityIdx]);
    }

    private void toggleToolbar() {
        if (toolbar.getVisibility() == View.VISIBLE) {
            toolbar.setVisibility(View.GONE);
            ui.removeCallbacks(hideToolbarRunnable);
        } else {
            toolbar.setVisibility(View.VISIBLE);
            scheduleHide();
        }
    }

    private void scheduleHide() {
        ui.removeCallbacks(hideToolbarRunnable);
        ui.postDelayed(hideToolbarRunnable, 7000);
    }

    private void showKeyboardDialog() {
        final EditText et = new EditText(this);
        et.setHint("输入要发到电脑的文字（支持中文）");
        et.setTextColor(0xFFFFFFFF);
        et.setHintTextColor(0xFF7D90A8);
        et.setTextSize(16);
        et.setInputType(android.text.InputType.TYPE_CLASS_TEXT | android.text.InputType.TYPE_TEXT_FLAG_MULTI_LINE);
        et.setMinLines(2);
        et.setPadding(dp(16), dp(10), dp(16), dp(10));
        int pad = dp(16);
        android.widget.FrameLayout wrap = new android.widget.FrameLayout(this);
        wrap.setPadding(pad, dp(8), pad, 0);
        wrap.addView(et);

        AlertDialog dlg = new AlertDialog.Builder(this)
                .setTitle("发送文字到电脑")
                .setView(wrap)
                .setPositiveButton("发送", (d, w) -> {
                    String text = et.getText().toString();
                    if (!text.isEmpty()) {
                        Session s = session;
                        if (s != null) {
                            try {
                                JSONObject o = new JSONObject();
                                o.put("t", "txt");
                                o.put("s", text);
                                s.sendCtrl(o.toString());
                            } catch (Exception ignored) {}
                        }
                    }
                })
                .setNegativeButton("取消", null)
                .create();
        dlg.getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_STATE_VISIBLE);
        dlg.show();
        et.requestFocus();
    }

    // ===================================================================== 工具方法

    private int dp(int v) {
        return Math.round(TypedValue.applyDimension(TypedValue.COMPLEX_UNIT_DIP, v, getResources().getDisplayMetrics()));
    }

    private static String fmt(double v, int decimals) {
        return String.format(Locale.US, "%." + decimals + "f", v);
    }
}