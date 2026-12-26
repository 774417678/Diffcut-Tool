package io.diffcut.mobile;

import android.app.*;
import android.content.Context;
import android.content.res.ColorStateList;
import android.graphics.*;
import android.graphics.drawable.*;
import android.view.*;
import android.widget.*;
import java.util.*;

/** Modal window with independent navigation and content scroll targets. */
final class PanelDialog extends Dialog {
    static final int ACCENT=0xff6445ad, INK=0xff262039, GRAY=0xff69647a, TINT=0xffeee9fc;
    private final LinearLayout nav;
    private final FrameLayout pages;
    private final List<TextView> tabs=new ArrayList<>();
    private final boolean narrow;
    private int selected=-1;

    PanelDialog(Activity owner,String close) {
        super(owner,android.R.style.Theme_Material_Light_NoActionBar);
        Context c=getContext();
        Window window=getWindow();
        window.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
        window.setDimAmount(.52f);
        window.addFlags(WindowManager.LayoutParams.FLAG_DIM_BEHIND);
        window.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE|WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_HIDDEN);
        setCanceledOnTouchOutside(false);
        int w=owner.getWindow().getDecorView().getWidth(),h=owner.getWindow().getDecorView().getHeight();
        narrow=w<dp(500);
        LinearLayout box=new LinearLayout(c);box.setBackground(round(c,Color.WHITE,20));box.setClipToOutline(true);
        LinearLayout rail=new LinearLayout(c);rail.setOrientation(LinearLayout.VERTICAL);rail.setBackgroundColor(0xfff7f5fc);
        rail.setPadding(dp(8),dp(8),dp(8),dp(8));
        box.addView(rail,narrow?Math.max(dp(94),w/3):dp(156),-1);
        ScrollView scroll=new ScrollView(c);scroll.setOverScrollMode(View.OVER_SCROLL_NEVER);
        nav=new LinearLayout(c);nav.setOrientation(LinearLayout.VERTICAL);scroll.addView(nav);
        rail.addView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        TextView done=label(c,close,15,Color.WHITE,true);done.setGravity(Gravity.CENTER);
        done.setMinHeight(dp(48));done.setBackground(feedback(c,ACCENT));done.setOnClickListener(v->dismiss());
        rail.addView(done,-1,-2);
        pages=new FrameLayout(c);box.addView(pages,new LinearLayout.LayoutParams(0,-1,1));
        setContentView(box);
        window.setLayout(Math.min(dp(784),w-dp(24)),Math.min(dp(480),h-dp(24)));
    }
    private int dp(int n){return Math.round(n*getContext().getResources().getDisplayMetrics().density);}
    static GradientDrawable round(Context c,int color,int radius){
        GradientDrawable d=new GradientDrawable();d.setColor(color);d.setCornerRadius(radius*c.getResources().getDisplayMetrics().density);return d;
    }
    static RippleDrawable feedback(Context c,int color){
        return new RippleDrawable(ColorStateList.valueOf(color==ACCENT?0x45ffffff:0x306445ad),round(c,color,12),round(c,Color.WHITE,12));
    }
    static TextView label(Context c,String value,int size,int color,boolean bold){
        TextView t=new TextView(c);t.setText(value);t.setTextSize(size);t.setTextColor(color);
        if(bold)t.setTypeface(Typeface.DEFAULT_BOLD);return t;
    }
    void addPage(String title,View content,Runnable enter){
        int index=tabs.size();
        TextView tab=label(getContext(),title,narrow?13:15,INK,true);
        tab.setMinHeight(dp(48));tab.setGravity(Gravity.CENTER);tab.setFocusable(true);
        nav.addView(tab,-1,-2);tabs.add(tab);content.setVisibility(View.GONE);pages.addView(content,-1,-1);
        tab.setOnClickListener(v->{
            if(selected==index)return;
            View focus=getCurrentFocus();
            if(focus instanceof EditText){
                getContext().getSystemService(android.view.inputmethod.InputMethodManager.class).hideSoftInputFromWindow(focus.getWindowToken(),0);
                focus.clearFocus();
            }
            selected=index;
            for(int i=0;i<tabs.size();i++){
                TextView t=tabs.get(i);t.setSelected(i==index);
                t.setBackground(round(getContext(),i==index?TINT:Color.TRANSPARENT,12));t.setTextColor(i==index?ACCENT:INK);
                pages.getChildAt(i).setVisibility(i==index?View.VISIBLE:View.GONE);
            }
            if(enter!=null)enter.run();
        });
        if(index==0)tab.performClick();
    }
    LinearLayout page(String title){
        ScrollView scroll=new ScrollView(getContext());scroll.setOverScrollMode(View.OVER_SCROLL_NEVER);
        LinearLayout list=new LinearLayout(getContext());list.setOrientation(LinearLayout.VERTICAL);
        int x=dp(narrow?12:22);list.setPadding(x,dp(10),x,dp(10));scroll.addView(list);
        addPage(title,scroll,null);return list;
    }
    private LinearLayout row(LinearLayout list,String title,String hint){
        Context c=getContext();
        if(list.getChildCount()>0){View line=new View(c);line.setBackgroundColor(0xffedeaf3);list.addView(line,-1,dp(1));}
        LinearLayout row=new LinearLayout(c);row.setGravity(Gravity.CENTER_VERTICAL);row.setMinimumHeight(dp(62));
        row.setBackground(feedback(c,Color.TRANSPARENT));row.setPadding(0,dp(10),0,dp(10));list.addView(row,-1,-2);
        LinearLayout info=new LinearLayout(c);info.setOrientation(LinearLayout.VERTICAL);info.setPadding(0,0,dp(8),0);
        row.addView(info,new LinearLayout.LayoutParams(0,-2,1));
        info.addView(label(c,title,16,INK,true));
        if(!hint.isEmpty()){TextView sub=label(c,hint,13,GRAY,false);sub.setPadding(0,dp(3),0,0);info.addView(sub);}
        return row;
    }
    void link(LinearLayout list,String title,String hint,Runnable click){
        LinearLayout row=row(list,title,hint);row.addView(label(getContext(),"›",23,ACCENT,true));
        row.setFocusable(true);row.setOnClickListener(v->click.run());
    }
    void button(LinearLayout list,String title,String hint,Runnable click){
        Context c=getContext();
        if(list.getChildCount()>0){View line=new View(c);line.setBackgroundColor(0xffedeaf3);list.addView(line,-1,dp(1));}
        TextView b=label(c,title,16,Color.WHITE,true);
        b.setGravity(Gravity.CENTER);b.setMinHeight(dp(48));b.setBackground(feedback(c,ACCENT));
        b.setFocusable(true);b.setOnClickListener(v->click.run());
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(-1,-2);
        lp.topMargin=dp(14);lp.bottomMargin=dp(4);list.addView(b,lp);
        if(!hint.isEmpty()){
            TextView sub=label(c,hint,13,GRAY,false);sub.setGravity(Gravity.CENTER);
            sub.setPadding(0,dp(4),0,dp(6));list.addView(sub);
        }
    }
    void toggle(LinearLayout list,String title,String hint,boolean checked,java.util.function.Consumer<Boolean> change){
        LinearLayout row=row(list,title,hint);Switch sw=new Switch(getContext());sw.setChecked(checked);
        int[][] states={{android.R.attr.state_checked},{}};
        sw.setTrackTintList(new ColorStateList(states,new int[]{0xffcbbcf1,0xffc7c5ce}));
        sw.setThumbTintList(new ColorStateList(states,new int[]{ACCENT,0xfff6f5fc}));
        sw.setContentDescription(title);sw.setOnCheckedChangeListener((v,on)->change.accept(on));row.addView(sw);
        row.setOnClickListener(v->sw.toggle());
    }
}
