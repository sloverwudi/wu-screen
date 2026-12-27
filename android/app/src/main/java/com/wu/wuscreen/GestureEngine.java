package com.wu.wuscreen;

/**
 * 触控手势状态机（纯 Java，不依赖 Android，可在电脑 JVM 上单独测试）。
 *
 * 直接模式（手指点哪里，鼠标到哪里）：
 *   · 单指轻点        → 左键单击
 *   · 单指移动        → 拖拽（左键按下 + 移动）
 *   · 单指按住不动0.55秒 → 右键单击
 *   · 双指上下滑      → 滚轮
 *   · 双指轻点        → 右键单击
 *
 * 触控板模式（像笔记本触控板一样相对移动）：
 *   · 单指滑动        → 鼠标相对移动
 *   · 单指轻点        → 左键单击
 *   · 单指按住不动0.55秒再滑 → 按住左键拖拽
 *   · 双指上下滑      → 滚轮
 *   · 双指轻点        → 右键单击
 *
 * 坐标均为相对于电脑画面的归一化坐标（0~1）。
 */
public final class GestureEngine {

    public interface Sink {
        /** 鼠标移动到归一化坐标（绝对定位） */
        void move(double x, double y);
        void leftDown();
        void leftUp();
        void rightClick();
        /** 滚轮格数，正数向上 */
        void wheel(int d);
        /** 触控板相对移动（归一化增量，由调用方换算成像素） */
        void relMove(double dx, double dy);
    }

    public static final int MODE_DIRECT = 0;
    public static final int MODE_TRACKPAD = 1;

    public static final long LONG_PRESS_MS = 550;
    private static final double SLOP = 0.010;        // 超过这个位移就判定为“拖动”而不是“点按”
    private static final double TAP_SLOP = 0.012;    // 触控板：超过这个总位移就不算“轻点”
    private static final double WHEEL_STEP = 0.022;  // 双指滑动多少距离滚一格
    private static final long TWO_FINGER_TAP_MS = 350;

    private static final int IDLE = 0;
    private static final int PENDING = 1;   // 直接模式：手指按下，等待判定点按/拖动/长按
    private static final int DRAG = 2;      // 直接模式：左键已按下，正在拖
    private static final int LONG_DONE = 3; // 直接模式：已触发右键，等抬手
    private static final int SCROLL = 4;    // 双指滚动中
    private static final int CONSUMED = 5;  // 忽略剩余手指直到全部抬起
    private static final int T_PENDING = 6; // 触控板：手指按下
    private static final int T_MOVING = 7;  // 触控板：滑动中
    private static final int T_HOLD = 8;    // 触控板：长按后按住左键拖动

    private Sink sink;
    private int mode = MODE_DIRECT;
    private int state = IDLE;

    private double downX, downY, lastX, lastY;
    private long downTime;
    private double tapMoved;

    private double scrollLastMidY;
    private double scrollAccum;
    private double scrollTravel;
    private long scrollStart;
    private boolean scrollMoved;

    public void setSink(Sink sink) { this.sink = sink; }

    public int getMode() { return mode; }

    public void setMode(int newMode) {
        if (newMode == mode) return;
        releaseHeld();
        mode = newMode;
        state = IDLE;
    }

    /** 手指按下（ACTION_DOWN） */
    public void down(long t, double x, double y) {
        if (sink == null) return;
        releaseHeld();
        downX = x; downY = y; lastX = x; lastY = y; downTime = t;
        if (mode == MODE_DIRECT) {
            state = PENDING;
            sink.move(x, y); // 鼠标先跟到手指位置，点击/长按立即生效
        } else {
            state = T_PENDING;
            tapMoved = 0;
        }
    }

    /** 单指移动（pointerCount == 1 的 ACTION_MOVE） */
    public void move(long t, double x, double y) {
        if (sink == null) return;
        switch (state) {
            case PENDING:
                if (dist(x, y, downX, downY) > SLOP) {
                    state = DRAG;
                    sink.leftDown();
                    sink.move(x, y);
                }
                break;
            case DRAG:
                sink.move(x, y);
                break;
            case T_PENDING:
            case T_MOVING:
            case T_HOLD: {
                double dx = x - lastX, dy = y - lastY;
                if (dx != 0 || dy != 0) {
                    sink.relMove(dx, dy);
                    if (state == T_PENDING) {
                        tapMoved += Math.abs(dx) + Math.abs(dy);
                        if (tapMoved > TAP_SLOP) state = T_MOVING;
                    }
                }
                break;
            }
            default:
                break;
        }
        lastX = x; lastY = y;
    }

    /** 长按计时到点（由界面在按下 550ms 后调用） */
    public void longPress(long t) {
        if (sink == null) return;
        if (t - downTime < LONG_PRESS_MS - 60) return;
        if (mode == MODE_DIRECT) {
            if (state == PENDING) {
                state = LONG_DONE;
                sink.rightClick();
            }
        } else {
            if (state == T_PENDING) {
                sink.leftDown();
                state = T_HOLD;
            }
        }
    }

    /** 第二根手指按下（ACTION_POINTER_DOWN），midY 为两指中点的归一化 y */
    public void pointerDown(long t, double midY) {
        if (sink == null) return;
        if (state == DRAG || state == T_HOLD) sink.leftUp();
        state = SCROLL;
        scrollLastMidY = midY;
        scrollAccum = 0;
        scrollTravel = 0;
        scrollStart = t;
        scrollMoved = false;
    }

    /** 多指移动（pointerCount >= 2 的 ACTION_MOVE） */
    public void multiMove(long t, double midY) {
        if (sink == null || state != SCROLL) return;
        double d = midY - scrollLastMidY;
        scrollLastMidY = midY;
        scrollAccum += d;
        scrollTravel += Math.abs(d);
        // 手指往上滑（d < 0）=> 页面内容往下滚 => 滚轮向下（-1）
        while (scrollAccum <= -WHEEL_STEP) {
            sink.wheel(-1);
            scrollAccum += WHEEL_STEP;
            scrollMoved = true;
        }
        while (scrollAccum >= WHEEL_STEP) {
            sink.wheel(1);
            scrollAccum -= WHEEL_STEP;
            scrollMoved = true;
        }
    }

    /** 一根手指抬起（ACTION_POINTER_UP），remaining 为抬起后仍按着的手指数 */
    public void pointerUp(long t, int remaining) {
        if (sink == null) return;
        if (state == SCROLL) {
            if (!scrollMoved && scrollTravel < 0.006 && t - scrollStart < TWO_FINGER_TAP_MS) {
                sink.rightClick(); // 双指轻点 = 右键（滑过一段距离的不算轻点）
            }
            state = remaining > 0 ? CONSUMED : IDLE;
        } else if (state == CONSUMED && remaining == 0) {
            state = IDLE;
        }
    }

    /** 最后一根手指抬起（ACTION_UP） */
    public void up(long t) {
        if (sink == null) return;
        switch (state) {
            case PENDING:
                sink.leftDown();
                sink.leftUp();
                break;
            case DRAG:
                sink.leftUp();
                break;
            case T_PENDING:
                sink.leftDown();
                sink.leftUp();
                break;
            case T_HOLD:
                sink.leftUp();
                break;
            default:
                break;
        }
        state = IDLE;
    }

    /** 触摸被系统取消（ACTION_CANCEL）或视图失焦 */
    public void cancel() {
        releaseHeld();
        state = IDLE;
    }

    private void releaseHeld() {
        if (sink == null) return;
        if (state == DRAG || state == T_HOLD) sink.leftUp();
    }

    private static double dist(double x1, double y1, double x2, double y2) {
        double dx = x1 - x2, dy = y1 - y2;
        return Math.sqrt(dx * dx + dy * dy);
    }
}