package io.diffcut.mobile;

import android.content.SharedPreferences;
import android.graphics.*;
import android.graphics.drawable.GradientDrawable;
import android.view.*;
import android.widget.*;

/** A single, movable menu target. Never rewrites the user's pad coordinates. */
final class MenuHandle extends TextView {
    private final FrameLayout keys;
    private final SharedPreferences prefs;
    private final int margin,side,slop;
    private float downX,downY,left,top;
    private boolean dragging;

    MenuHandle(PlayerActivity owner, FrameLayout keys, Runnable click){
        super(owner);this.keys=keys;
        prefs=owner.getSharedPreferences("workspace",0);
        margin=owner.dp(6);side=owner.dp(48);
        slop=ViewConfiguration.get(owner).getScaledTouchSlop();
        setLayoutParams(new FrameLayout.LayoutParams(side,side));
        setText("☰");setTextSize(18);setTextColor(Color.WHITE);setGravity(Gravity.CENTER);
        setContentDescription("游戏菜单，拖动可移位");setFocusable(true);
        GradientDrawable bg=PanelDialog.round(owner,0x99302749,24);bg.setStroke(owner.dp(1),0x77ffffff);
        setBackground(new android.graphics.drawable.InsetDrawable(bg,owner.dp(4)));
        setOnClickListener(v->click.run());
        keys.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob)->{if(!dragging)place();});
    }
    private int maxX(){return Math.max(0,keys.getWidth()-side);}
    private int maxY(){return Math.max(0,keys.getHeight()-side);}
    void place(){
        if(keys.getWidth()==0)return;
        int w=maxX(),h=maxY();
        int tx=Math.round(prefs.getFloat("menuX",1)*w),ty=Math.round(prefs.getFloat("menuY",0)*h);
        // Search only the perimeter. The actual hit areas include the transparent corners.
        int bx=tx,by=ty;long best=Long.MAX_VALUE;
        int dx=Math.min(margin,w/2),dy=Math.min(margin,h/2);
        for(int edge=0;edge<4;edge++){
            int length=edge<2?w-2*dx:h-2*dy;
            for(int offset=0;offset<length+margin;offset+=margin){
                int x=edge<2?dx+Math.min(offset,length):edge==2?dx:w-dx;
                int y=edge>=2?dy+Math.min(offset,length):edge==0?dy:h-dy;
                long cost=(long)(tx-x)*(tx-x)+(long)(ty-y)*(ty-y);
                for(int i=0;i<keys.getChildCount();i++){
                    View c=keys.getChildAt(i);if(c.getVisibility()!=VISIBLE)continue;
                    int l=Math.round(c.getX())-margin,t=Math.round(c.getY())-margin,size=c.getLayoutParams().width+2*margin;
                    int ox=Math.min(x+side,l+size)-Math.max(x,l),oy=Math.min(y+side,t+size)-Math.max(y,t);
                    if(ox>0 && oy>0)cost+=1000000000L+1000L*ox*oy;
                }
                if(cost<best){best=cost;bx=x;by=y;}
            }
        }
        setX(bx);setY(by);
    }
    @Override public boolean onTouchEvent(MotionEvent e){
        switch(e.getActionMasked()){
            case MotionEvent.ACTION_DOWN:
                downX=e.getRawX();downY=e.getRawY();left=getX();top=getY();dragging=false;break;
            case MotionEvent.ACTION_MOVE:
                float dx=e.getRawX()-downX,dy=e.getRawY()-downY;
                if(!dragging && Math.hypot(dx,dy)>slop)dragging=true;
                if(dragging){setX(Math.max(0,Math.min(maxX(),left+dx)));setY(Math.max(0,Math.min(maxY(),top+dy)));}
                break;
            case MotionEvent.ACTION_UP:
                if(!dragging)return performClick();
                prefs.edit().putFloat("menuX",getX()/Math.max(1,maxX())).putFloat("menuY",getY()/Math.max(1,maxY())).apply();
                dragging=false;place();break;
            case MotionEvent.ACTION_CANCEL:dragging=false;place();break;
        }
        return true;
    }
}
