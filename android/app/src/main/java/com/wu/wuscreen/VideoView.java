package com.wu.wuscreen;

import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.PixelFormat;
import android.graphics.RectF;
import android.os.SystemClock;
import android.util.AttributeSet;
import android.view.MotionEvent;
import android.view.SurfaceHolder;
import android.view.SurfaceView;

/**
 * 视频显示 + 触摸采集视图：
 *  - 在独立 Surface 上绘制电脑画面（适应 / 铺满两种显示方式）
 *  - 把触摸事件换算成相对电脑画面的归一化坐标，交给 TouchListener（手势状态机）
 */
public final class VideoView extends SurfaceView implements SurfaceHolder.Callback {

    public interface TouchListener {
        void onTouchDown(long t, double x, double y);
        void onTouchMove(long t, double x, double y);
        void onTouchMultiMove(long t, double midY);
        void onTouchPointerDown(long t, double midY);
        void onTouchPointerUp(long t, int remaining);
        void onTouchUp(long t);
        void onTouchCancel();
        void onLongPressTimeout(long t);
    }

    private static final long LONG_PRESS_DELAY = GestureEngine.LONG_PRESS_MS;

    private final Paint paint = new Paint(Paint.FILTER_BITMAP_FLAG);
    private final Object lock = new Object();
    private final RectF dst = new RectF();
    private final float[] tmp = new float[2];

    private Bitmap pending;
    private Bitmap last;
    private boolean drawScheduled;

    private int imgW = 16, imgH = 10;
    private boolean fillMode = false;
    private boolean surfaceReady = false;

    private TouchListener touchListener;
    private boolean longPressFired;
    private final Runnable longPressRunnable = () -> {
        if (touchListener != null && !longPressFired) {
            longPressFired = true;
            touchListener.onLongPressTimeout(SystemClock.uptimeMillis());
        }
    };

    private final Runnable drawTask = () -> {
        Bitmap bmp;
        synchronized (lock) {
            bmp = pending;
            pending = null;
            drawScheduled = false;
        }
        if (bmp != null) drawNow(bmp);
    };

    public VideoView(Context c) { super(c); init(); }

    public VideoView(Context c, AttributeSet a) { super(c, a); init(); }

    public VideoView(Context c, AttributeSet a, int defStyle) { super(c, a, defStyle); init(); }

    private void init() {
        getHolder().addCallback(this);
        getHolder().setFormat(PixelFormat.RGBA_8888);
        setFocusable(true);
    }

    public void setTouchListener(TouchListener l) { this.touchListener = l; }

    public void setFillMode(boolean fill) { this.fillMode = fill; }

    public boolean isFillMode() { return fillMode; }

    /** 用最后一帧按当前显示方式立即重画（切换适应/铺满时调用） */
    public void redrawLast() {
        Bitmap b = last;
        if (b != null && !b.isRecycled()) postFrame(b);
    }

    /** 后台线程调用：投递最新一帧（来不及画的旧帧会被直接丢弃，不排队） */
    public void postFrame(Bitmap bmp) {
        synchronized (lock) {
            pending = bmp;
            if (drawScheduled) return;
            drawScheduled = true;
        }
        post(drawTask);
    }

    /** 清屏（断开连接时调用） */
    public void clear() {
        synchronized (lock) {
            pending = null;
            last = null;
        }
        post(() -> {
            if (!surfaceReady) return;
            Canvas c = null;
            try {
                c = getHolder().lockCanvas();
                if (c != null) c.drawColor(Color.BLACK);
            } catch (Exception ignored) {
            } finally {
                if (c != null) {
                    try { getHolder().unlockCanvasAndPost(c); } catch (Exception ignored) {}
                }
            }
        });
    }

    private void drawNow(Bitmap bmp) {
        last = bmp;
        imgW = bmp.getWidth();
        imgH = bmp.getHeight();
        if (!surfaceReady) return;
        Canvas c = null;
        try {
            c = getHolder().lockCanvas();
            if (c == null) return;
            int vw = c.getWidth(), vh = c.getHeight();
            if (vw <= 0 || vh <= 0) return;
            computeDst(vw, vh);
            c.drawColor(Color.BLACK);
            c.drawBitmap(bmp, null, dst, paint);
        } catch (Exception ignored) {
        } finally {
            if (c != null) {
                try { getHolder().unlockCanvasAndPost(c); } catch (Exception ignored) {}
            }
        }
    }

    /** 计算画面在视图里的显示矩形 */
    private void computeDst(float vw, float vh) {
        float ia = imgW / (float) imgH;
        float va = vw / vh;
        if (!fillMode) {
            // 适应：完整显示，留黑边
            if (ia > va) {
                float w = vw, h = vw / ia;
                dst.set(0, (vh - h) / 2f, w, (vh + h) / 2f);
            } else {
                float h = vh, w = vh * ia;
                dst.set((vw - w) / 2f, 0, (vw + w) / 2f, h);
            }
        } else {
            // 铺满：等比放大铺满，裁掉多余部分
            if (ia > va) {
                float h = vh, w = vh * ia;
                dst.set((vw - w) / 2f, 0, (vw + w) / 2f, h);
            } else {
                float w = vw, h = vw / ia;
                dst.set(0, (vh - h) / 2f, w, (vh + h) / 2f);
            }
        }
    }

    private boolean norm(float vx, float vy, float[] out) {
        if (dst.width() <= 0 || dst.height() <= 0) return false;
        double nx = (vx - dst.left) / dst.width();
        double ny = (vy - dst.top) / dst.height();
        out[0] = (float) clamp01(nx);
        out[1] = (float) clamp01(ny);
        return true;
    }

    private double normY(float vy) {
        if (dst.height() <= 0) return 0;
        return clamp01((vy - dst.top) / dst.height());
    }

    private boolean insideDst(float vx, float vy) {
        return dst.width() > 0 && dst.height() > 0
                && vx >= dst.left && vx <= dst.right && vy >= dst.top && vy <= dst.bottom;
    }

    private double midY(MotionEvent e) {
        return (normY(e.getY(0)) + normY(e.getY(1))) / 2.0;
    }

    private void cancelLongPressTimer() {
        removeCallbacks(longPressRunnable);
    }

    @Override
    public boolean onTouchEvent(MotionEvent e) {
        TouchListener l = touchListener;
        if (l == null) return super.onTouchEvent(e);
        long t = e.getEventTime();
        int action = e.getActionMasked();
        switch (action) {
            case MotionEvent.ACTION_DOWN: {
                if (dst.width() <= 0) return true;
                if (!insideDst(e.getX(), e.getY())) return true; // 点在黑边上，忽略
                if (!norm(e.getX(), e.getY(), tmp)) return true;
                longPressFired = false;
                cancelLongPressTimer();
                postDelayed(longPressRunnable, LONG_PRESS_DELAY);
                l.onTouchDown(t, tmp[0], tmp[1]);
                return true;
            }
            case MotionEvent.ACTION_POINTER_DOWN: {
                cancelLongPressTimer();
                if (e.getPointerCount() >= 2) {
                    l.onTouchPointerDown(t, midY(e));
                }
                return true;
            }
            case MotionEvent.ACTION_MOVE: {
                if (e.getPointerCount() >= 2) {
                    cancelLongPressTimer();
                    l.onTouchMultiMove(t, midY(e));
                } else if (norm(e.getX(), e.getY(), tmp)) {
                    l.onTouchMove(t, tmp[0], tmp[1]);
                }
                return true;
            }
            case MotionEvent.ACTION_POINTER_UP: {
                l.onTouchPointerUp(t, e.getPointerCount() - 1);
                return true;
            }
            case MotionEvent.ACTION_UP: {
                cancelLongPressTimer();
                l.onTouchUp(t);
                return true;
            }
            case MotionEvent.ACTION_CANCEL: {
                cancelLongPressTimer();
                l.onTouchCancel();
                return true;
            }
            default:
                return true;
        }
    }

    @Override
    public void surfaceCreated(SurfaceHolder holder) {
        surfaceReady = true;
        // 画面静止时新帧可能过一会儿才来：先用上一帧重画一次
        Bitmap b = last;
        if (b != null) {
            post(() -> {
                if (b == last) drawNow(b);
            });
        }
    }

    @Override
    public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
        surfaceReady = true;
        Bitmap b = last;
        if (b != null) post(() -> { if (b == last) drawNow(b); });
    }

    @Override
    public void surfaceDestroyed(SurfaceHolder holder) {
        surfaceReady = false;
        synchronized (lock) {
            pending = null;
        }
    }

    private static double clamp01(double v) {
        if (v < 0) return 0;
        if (v > 1) return 1;
        return v;
    }
}