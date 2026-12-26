package io.diffcut.mobile;

import static io.diffcut.mobile.RenderPlan.Mode.*;

public final class AndroidRenderPlanTest {
    private static void check(boolean ok) { if(!ok) throw new AssertionError(); }

    public static void main(String[] args) {
        RenderPlan mv=new RenderPlan(AUTO,AUTO,true,true);
        check(mv.current==GECKO);
        check(mv.retry(true) && mv.current==CANVAS);
        check(mv.retry(false) && mv.current==WEBVIEW);
        check(!mv.retry(true));

        RenderPlan mz=new RenderPlan(AUTO,CANVAS,false,true);
        check(mz.current==GECKO && mz.retry(true) && mz.current==WEBVIEW);
        check(!mz.retry(true));

        RenderPlan cached=new RenderPlan(AUTO,WEBVIEW,true,true);
        check(cached.current==WEBVIEW && cached.retry(false) && cached.current==GECKO);
        check(cached.retry(true) && cached.current==CANVAS && !cached.retry(true));

        RenderPlan legacy=new RenderPlan(AUTO,WEBVIEW,true,false);
        check(legacy.current==GECKO);
        check(legacy.retry(true) && legacy.current==CANVAS && !legacy.retry(false));
        check(!new RenderPlan(AUTO,AUTO,false,false).retry(false));
        check(!new RenderPlan(GECKO,WEBVIEW,true,true).retry(true));
        check(!new RenderPlan(WEBVIEW,GECKO,false,true).retry(false));

        RenderPlan active=new RenderPlan(AUTO,AUTO,true,true);
        check(!active.sample(true,true,12) && !active.retry(true));
        check(!active.sample(true,true,12));
        check(!active.sample(true,false,15));
        check(!active.sample(true,true,16));
        check(active.sample(true,true,17) && !active.retry(false));
        System.out.println("Android render plan OK");
    }
}
