package io.diffcut.mobile;

import java.util.EnumSet;

/** One launch. A renderer can be attempted at most once, even after a cached choice fails. */
final class RenderPlan {
    enum Mode { AUTO, GECKO, WEBVIEW, CANVAS }
    final Mode preference;
    private final boolean mv, linked;
    private final EnumSet<Mode> tried=EnumSet.noneOf(Mode.class);
    Mode current;
    private int lastFrame=-1;
    boolean entered, confirmed;

    RenderPlan(Mode preference,Mode cached,boolean mv,boolean linked) {
        this.mv=mv;
        this.linked=linked;
        this.preference=valid(preference);
        current=this.preference==Mode.AUTO ? valid(cached) : this.preference;
        if(current==Mode.AUTO || (!linked && this.preference==Mode.AUTO && current==Mode.WEBVIEW))
            current=Mode.GECKO;
        tried.add(current);
    }

    private Mode valid(Mode mode) { return !mv && mode==Mode.CANVAS ? Mode.AUTO : mode; }

    boolean sample(boolean active,boolean drawing,int frame) {
        entered|=active;
        if(drawing && lastFrame>=0 && frame>lastFrame) confirmed=true;
        lastFrame=drawing?frame:-1;
        return confirmed;
    }

    boolean retry(boolean gpu) {
        if(preference!=Mode.AUTO || entered || confirmed) return false;
        if(gpu && mv && current==Mode.GECKO && tried.add(Mode.CANVAS)) {
            current=Mode.CANVAS;
        } else if(linked && current!=Mode.WEBVIEW && tried.add(Mode.WEBVIEW)) {
            current=Mode.WEBVIEW;
        } else if(linked && current==Mode.WEBVIEW && !tried.contains(Mode.CANVAS) && tried.add(Mode.GECKO)) {
            current=Mode.GECKO;
        } else return false;
        lastFrame=-1;
        return true;
    }
}
