package io.diffcut.mobile;

import android.app.Activity;
import android.graphics.*;
import android.os.*;
import android.view.*;
import android.widget.FrameLayout;
import java.util.*;
import org.json.*;

/** Shared visual layout for editing and playing. Each child owns its pointer. */
final class GamePad {
    interface Listener { void key(int code,boolean down); void edit(int index); }
    final FrameLayout parent;
    final Listener listener;
    final boolean editing;
    final List<Control> controls=new ArrayList<>();
    final Map<Integer,Integer> counts=new HashMap<>();
    final Vibrator vibrator;
    JSONObject profile;
    boolean visible=true;
    float previewScale=1; // editor only; same control geometry at reduced viewport size
    GamePad(FrameLayout parent,boolean edit,Listener listener) {
        this.parent=parent; editing=edit; this.listener=listener;
        vibrator=(Vibrator)parent.getContext().getSystemService(Activity.VIBRATOR_SERVICE);
        parent.setMotionEventSplittingEnabled(true);
        parent.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob)->{
            if(r-l!=or-ol || b-t!=ob-ot) for(Control c:controls) c.place();
        });
    }
    void show(JSONObject next) {
        release(); profile=next;
        for(Control c:controls) parent.removeView(c);
        controls.clear();
        JSONArray list=profile.optJSONArray("elements");
        for(int i=0;i<list.length();i++) {
            Control c=new Control(list.optJSONObject(i),i); controls.add(c);
            parent.addView(c,new FrameLayout.LayoutParams(1,1)); c.place();
            c.setVisibility(visible?View.VISIBLE:View.GONE);
        }
    }
    void toggle() {
        release();visible=!visible;
        for(Control c:controls)c.setVisibility(visible?View.VISIBLE:View.GONE);
    }
    void release() { for(Control c:controls) c.stop(); }
    void send(int code,boolean down) {
        int old=counts.getOrDefault(code,0), n=Math.max(0,old+(down?1:-1));
        if(n==0) counts.remove(code); else counts.put(code,n);
        if((old==0)!=(n==0)) listener.key(code,n>0);
    }
    private static float clamp(float v,float low,float high) { return Math.max(low,Math.min(high,v)); }
    private final class Control extends View {
        final JSONObject e;
        final int index;
        final boolean stick;
        final Paint paint=new Paint(Paint.ANTI_ALIAS_FLAG);
        final Set<Integer> held=new HashSet<>();
        float x0,y0,left0,top0,dx,dy,cx,cy;
        boolean moved,active;
        Control(JSONObject element,int i) {
            super(parent.getContext()); e=element;index=i; stick="stick".equals(e.optString("type"));
            setContentDescription(stick?"摇杆":e.optString("name")); setClickable(true);
        }
        void place() {
            int w=parent.getWidth(),h=parent.getHeight(); if(w==0||h==0) return;
            float density=getResources().getDisplayMetrics().density;
            float base=Math.min(67*density,Math.max(42*density,h/previewScale*.127f))*previewScale;
            int side=Math.max(1,Math.min(Math.min(w,h),(int)(base*(stick?2.65:1)*e.optDouble("scale"))));
            FrameLayout.LayoutParams lp=(FrameLayout.LayoutParams)getLayoutParams();lp.width=lp.height=side;setLayoutParams(lp);
            setX(clamp((float)e.optDouble("x")*w-side*.5f,0,w-side));
            setY(clamp((float)e.optDouble("y")*h-side*.5f,0,h-side));
        }
        @Override protected void onDraw(Canvas canvas) {
            float r=getWidth()*.49f,mid=getWidth()*.5f;
            float alpha=(float)e.optDouble("alpha");
            paint.setStyle(Paint.Style.FILL); paint.setColor(Color.parseColor(e.optString("backgroundColor")));
            paint.setAlpha((int)(255*(active?.9f:editing?Math.max(.48f,alpha):alpha)));
            canvas.drawCircle(mid,mid,r,paint);
            if(stick) {
                paint.setColor(Color.parseColor(e.optString("deadzoneColor"))); paint.setAlpha(135);
                canvas.drawCircle(mid,mid,(float)e.optDouble("deadzone")*r,paint);
            }
            paint.setColor(Color.parseColor(e.optString("foregroundColor")));
            paint.setStyle(Paint.Style.STROKE);paint.setStrokeWidth(Math.max(2,r*.022f));paint.setAlpha(editing?210:125);
            canvas.drawCircle(mid,mid,r*.98f,paint);paint.setStyle(Paint.Style.FILL);paint.setAlpha(235);
            paint.setTextAlign(Paint.Align.CENTER); paint.setFakeBoldText(true);
            if(!stick) {
                String s=e.optString("name");paint.setTextSize(r*.54f);
                if(paint.measureText(s)>1.66f*r)paint.setTextSize(paint.getTextSize()*1.66f*r/paint.measureText(s));
                canvas.drawText(s,mid,mid-(paint.ascent()+paint.descent())/2,paint);
            } else {
                paint.setTextSize(r*.23f);
                canvas.drawText("▲",mid,mid-r*.56f,paint);canvas.drawText("▼",mid,mid+r*.75f,paint);
                canvas.drawText("◀",mid-r*.68f,mid+r*.08f,paint);canvas.drawText("▶",mid+r*.68f,mid+r*.08f,paint);
                if(e.optBoolean("centerCircle",true)) {
                    paint.setAlpha(active?205:130);canvas.drawCircle(mid+dx*r*.6f,mid+dy*r*.6f,r*.27f,paint);
                }
            }
        }
        private void buzz(String phase) {
            int ms=profile.optInt("vibrateMS"+phase),amp=profile.optInt("vibrateAMP"+phase);
            if(!editing && e.optBoolean("vibrate") && ms>0 && amp>0 && vibrator!=null && vibrator.hasVibrator())
                try { vibrator.vibrate(VibrationEffect.createOneShot(ms,amp)); } catch(SecurityException ignored) { }
        }
        void stop() {
            if(active) buzz("Up"); active=false;dx=dy=0;
            for(int code:held) send(code,false); held.clear();invalidate();
        }
        private void moveStick(MotionEvent ev) {
            float r=getWidth()*.5f;
            dx=(ev.getX()-cx)/r;dy=(ev.getY()-cy)/r;
            float len=(float)Math.hypot(dx,dy);if(len>1){ dx/=len;dy/=len; }
            Set<Integer> target=new HashSet<>();JSONObject maps=e.optJSONObject("maps");
            if(len>e.optDouble("deadzone")) {
                float ratio=e.optBoolean("fourWayMode",true)?1:.4142f;
                if(Math.abs(dx)>ratio*Math.abs(dy))target.add(maps.optInt(dx>0?"right":"left"));
                if(Math.abs(dy)>=ratio*Math.abs(dx))target.add(maps.optInt(dy>0?"down":"up"));
            }
            for(int k:held)if(!target.contains(k))send(k,false);
            for(int k:target)if(!held.contains(k))send(k,true);
            held.clear();held.addAll(target);invalidate();
        }
        @Override public boolean onTouchEvent(MotionEvent ev) {
            int a=ev.getActionMasked();
            if(a==MotionEvent.ACTION_DOWN) {
                x0=ev.getRawX(); y0=ev.getRawY(); left0=getX(); top0=getY();moved=false;active=true;
                if(!editing) {
                    buzz("Down");
                    if(stick) {
                        cx=e.optBoolean("autoCenter")?ev.getX():getWidth()*.5f;
                        cy=e.optBoolean("autoCenter")?ev.getY():getHeight()*.5f; moveStick(ev);
                    } else { int key=e.optInt("keyCode");held.add(key);send(key,true); }
                }
                invalidate();return true;
            }
            if(!active) return true;
            if(a==MotionEvent.ACTION_MOVE) {
                if(editing) {
                    float x=ev.getRawX()-x0,y=ev.getRawY()-y0;
                    if(Math.hypot(x,y)>ViewConfiguration.get(getContext()).getScaledTouchSlop())moved=true;
                    if(moved) { setX(clamp(left0+x,0,parent.getWidth()-getWidth()));setY(clamp(top0+y,0,parent.getHeight()-getHeight())); }
                } else if(stick)moveStick(ev);
            } else if(a==MotionEvent.ACTION_UP || a==MotionEvent.ACTION_CANCEL) {
                stop();
                if(editing && a==MotionEvent.ACTION_UP) {
                    if(!moved) listener.edit(index);
                    else try {
                        e.put("x",(getX()+getWidth()/2.0)/parent.getWidth());e.put("y",(getY()+getHeight()/2.0)/parent.getHeight());
                    } catch(JSONException ignored) { place(); }
                } else if(editing) place();
            }
            return true;
        }
    }
}
