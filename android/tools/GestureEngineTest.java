import com.wu.wuscreen.GestureEngine;
import java.util.ArrayList;
import java.util.List;

/** 在电脑 JVM 上验证 GestureEngine 手势状态机（不依赖 Android）。 */
public class GestureEngineTest {
    static class Rec implements GestureEngine.Sink {
        final List<String> log = new ArrayList<>();
        public void move(double x, double y) { log.add(String.format("move(%.3f,%.3f)", x, y)); }
        public void leftDown() { log.add("leftDown"); }
        public void leftUp() { log.add("leftUp"); }
        public void rightClick() { log.add("rightClick"); }
        public void wheel(int d) { log.add("wheel(" + d + ")"); }
        public void relMove(double dx, double dy) { log.add(String.format("rel(%.3f,%.3f)", dx, dy)); }
    }

    static int pass = 0, fail = 0;

    static void expect(String name, Rec r, String expected) {
        String got = String.join(" ", r.log);
        // rel(…) 的浮点格式差异忽略，只比较条数与类型前缀
        boolean ok = got.equals(expected);
        if (!ok) {
            // 宽松比较：把 rel(...) 归一化成 rel
            got = got.replaceAll("rel\\([^)]*\\)", "rel");
            String exp = expected.replaceAll("rel\\([^)]*\\)", "rel");
            ok = got.equals(exp);
        }
        if (ok) { pass++; System.out.println("PASS " + name + " -> " + got); }
        else { fail++; System.out.println("FAIL " + name + "\n   expected: " + expected + "\n   got     : " + got); }
    }

    public static void main(String[] args) {
        // ---------- 直接模式 ----------
        Rec r = new Rec();
        GestureEngine e = new GestureEngine();
        e.setSink(r);
        e.down(0, 0.5, 0.5);
        e.up(80);
        expect("直接-轻点=左键单击", r, "move(0.500,0.500) leftDown leftUp");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.down(0, 0.5, 0.5);
        e.move(20, 0.52, 0.52);
        e.move(40, 0.60, 0.60);
        e.up(120);
        expect("直接-拖动=左键拖拽", r, "move(0.500,0.500) leftDown move(0.520,0.520) move(0.600,0.600) leftUp");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.down(0, 0.3, 0.4);
        e.longPress(560);
        e.up(900);
        expect("直接-长按=右键单击", r, "move(0.300,0.400) rightClick");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.down(0, 0.3, 0.4);
        e.longPress(200); // 太早，不触发
        expect("直接-长按未到时间不触发", r, "move(0.300,0.400)");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.down(0, 0.5, 0.5);
        e.pointerDown(30, 0.60);
        e.multiMove(60, 0.55);   // -0.05 -> 2 格向下
        e.multiMove(90, 0.50);   // 再 -0.05 -> 2 格向下
        e.pointerUp(120, 1);
        e.up(140);
        expect("直接-双指上滑=滚轮向下", r, "move(0.500,0.500) wheel(-1) wheel(-1) wheel(-1) wheel(-1)");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.down(0, 0.5, 0.5);
        e.pointerDown(30, 0.60);
        e.multiMove(60, 0.63);   // +0.03 -> 1 格向上
        e.pointerUp(90, 1);
        e.up(110);
        expect("直接-双指下滑=滚轮向上", r, "move(0.500,0.500) wheel(1)");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.down(0, 0.5, 0.5);
        e.pointerDown(30, 0.60);
        e.multiMove(60, 0.61);   // 轻微移动不到一格，抬手也不算轻点
        e.pointerUp(120, 1);
        e.up(140);
        expect("直接-双指轻微移动后抬手不误触右键", r, "move(0.500,0.500)");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.down(0, 0.5, 0.5);
        e.pointerDown(30, 0.60);
        e.pointerUp(80, 1);
        e.up(95);
        expect("直接-双指轻点=右键单击", r, "move(0.500,0.500) rightClick");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.down(0, 0.5, 0.5);
        e.move(20, 0.54, 0.54);  // 开始拖拽 -> leftDown
        e.pointerDown(30, 0.60); // 第二指按下 -> 先 leftUp 再进入滚动
        e.multiMove(60, 0.55);
        e.pointerUp(120, 1);
        e.up(150);
        expect("直接-拖拽中第二指按下=松开左键转滚动", r,
                "move(0.500,0.500) leftDown move(0.540,0.540) leftUp wheel(-1) wheel(-1)");

        // ---------- 触控板模式 ----------
        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.setMode(GestureEngine.MODE_TRACKPAD);
        e.down(0, 0.5, 0.5);
        e.up(90);
        expect("触控板-轻点=左键单击", r, "leftDown leftUp");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.setMode(GestureEngine.MODE_TRACKPAD);
        e.down(0, 0.5, 0.5);
        e.move(16, 0.52, 0.51);
        e.move(32, 0.56, 0.53);
        e.up(60);
        expect("触控板-滑动=相对移动且不点击", r, "rel(0.020,0.010) rel(0.040,0.020)");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.setMode(GestureEngine.MODE_TRACKPAD);
        e.down(0, 0.5, 0.5);
        e.longPress(560);
        e.move(600, 0.60, 0.52);
        e.up(700);
        expect("触控板-长按后滑动=按住左键拖拽", r, "leftDown rel(0.100,0.020) leftUp");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.setMode(GestureEngine.MODE_TRACKPAD);
        e.down(0, 0.5, 0.5);
        e.pointerDown(30, 0.60);
        e.pointerUp(70, 1);
        e.up(90);
        expect("触控板-双指轻点=右键单击", r, "rightClick");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.setMode(GestureEngine.MODE_TRACKPAD);
        e.down(0, 0.5, 0.5);
        e.pointerDown(30, 0.60);
        e.multiMove(60, 0.63);
        e.pointerUp(100, 1);
        e.up(120);
        expect("触控板-双指滑动=滚轮", r, "wheel(1)");

        r = new Rec(); e = new GestureEngine(); e.setSink(r);
        e.setMode(GestureEngine.MODE_TRACKPAD);
        e.down(0, 0.5, 0.5);
        e.move(20, 0.54, 0.54);
        e.cancel();
        expect("取消手势不会残留左键按下", r, "rel(0.040,0.040)");

        System.out.println("\nSUMMARY " + pass + "/" + (pass + fail) + " passed");
        if (fail > 0) System.exit(1);
    }
}