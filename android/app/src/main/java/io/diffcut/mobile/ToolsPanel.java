package io.diffcut.mobile;

import android.graphics.Color;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.view.View;
import android.webkit.WebView;
import android.widget.*;

import java.util.ArrayList;
import java.util.List;
import java.util.function.Consumer;

/** Native in-game modification panel; game DOM layers cannot cover it. */
final class ToolsPanel extends ScrollView {
    private static final String GAME="if(!window.$gameParty)return encodeURIComponent('尚未进入游戏');";
    private static final String TOOLS="if(!window.DiffcutTools)return encodeURIComponent('修改工具未加载');";
    private final PlayerActivity activity;
    private final WebView web;
    private final TextView status;
    private final LinearLayout body;
    private final List<Integer> mapIds=new ArrayList<>();
    private final List<Integer> allIds=new ArrayList<>();
    private final List<String> allNames=new ArrayList<>();
    private final EditText mapSearch;
    private final ArrayAdapter<String> mapNames;

    ToolsPanel(PlayerActivity activity,WebView web) {
        super(activity);
        this.activity=activity; this.web=web;
        GradientDrawable bg=new GradientDrawable();
        bg.setColor(0xe0181422); bg.setCornerRadius(activity.dp(10)); bg.setStroke(activity.dp(1),0x55ffffff);
        setBackground(bg);
        body=new LinearLayout(activity);
        body.setOrientation(LinearLayout.VERTICAL);
        int pad=activity.dp(8);
        body.setPadding(pad,pad,pad,pad);
        addView(body);
        TextView header=text("✎ 修改工具 · 拖动移动",0xffffffff);
        header.setBackgroundColor(0x33ffffff);
        header.setGravity(android.view.Gravity.CENTER_VERTICAL);
        header.setPadding(pad,pad,pad,pad);
        final float[] from=new float[2];
        final int[] origin=new int[2];
        header.setOnTouchListener((v,event)->{
            FrameLayout.LayoutParams params=(FrameLayout.LayoutParams)getLayoutParams();
            if(params==null) return false;
            switch(event.getActionMasked()) {
                case android.view.MotionEvent.ACTION_DOWN:
                    requestDisallowInterceptTouchEvent(true);
                    from[0]=event.getRawX(); from[1]=event.getRawY();
                    origin[0]=params.leftMargin; origin[1]=params.topMargin;
                    return true;
                case android.view.MotionEvent.ACTION_MOVE:
                    View parent=(View)getParent();
                    if(parent==null) return true;
                    int left=Math.round(origin[0]+event.getRawX()-from[0]);
                    int top=Math.round(origin[1]+event.getRawY()-from[1]);
                    params.leftMargin=Math.max(0,Math.min(Math.max(0,parent.getWidth()-getWidth()),left));
                    params.topMargin=Math.max(0,Math.min(Math.max(0,parent.getHeight()-getHeight()),top));
                    setLayoutParams(params);
                    return true;
                case android.view.MotionEvent.ACTION_UP:
                case android.view.MotionEvent.ACTION_CANCEL:
                    requestDisallowInterceptTouchEvent(false);
                    return true;
            }
            return false;
        });
        body.addView(header);
        status=text("",0xff9fd3ff);
        status.setPadding(0,0,0,activity.dp(4));
        body.addView(status);
        mapNames=new ArrayAdapter<>(activity,android.R.layout.simple_spinner_item,new ArrayList<>());
        mapNames.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);

        final EditText gold=input("999999");
        body.addView(row("金钱",gold,
            button("设置",()->run("$gameParty._gold="+num(gold)+",$gameParty._gold","金钱",GAME))));

        final EditText speed=input("1");
        final CheckBox noclip=check("穿墙");
        noclip.setOnCheckedChangeListener((b,on)->run("DiffcutTools.setNoclip("+on+")","穿墙",TOOLS));
        body.addView(row("地图与速度",noclip,speed,
            button("应用速度",()->run("DiffcutTools.setSpeed("+num(speed)+")","速度",TOOLS))));

        final Spinner maps=new Spinner(activity);
        maps.setAdapter(mapNames);
        mapSearch=input("");
        mapSearch.setHint("搜索地图");
        mapSearch.addTextChangedListener(new android.text.TextWatcher() {
            public void afterTextChanged(android.text.Editable value) { filterMaps(value.toString()); }
            public void beforeTextChanged(CharSequence value,int start,int count,int after) { }
            public void onTextChanged(CharSequence value,int start,int before,int count) { }
        });
        body.addView(row("搜索地图",mapSearch));
        body.addView(row("目标地图",maps));

        final EditText mapX=input("8"), mapY=input("8");
        body.addView(row("传送坐标 X / Y",mapX,mapY,
            button("传送",()->{
                if(mapIds.isEmpty()) { status.setText("请先选择地图"); return; }
                int id=mapIds.get(Math.max(0,maps.getSelectedItemPosition()));
                run("DiffcutTools.teleport("+id+","+num(mapX)+","+num(mapY)+")","传送",GAME);
            })));
        body.addView(row("战斗",
            button("一键胜利",()->run("DiffcutTools.battle(true)","战斗",TOOLS)),
            button("一键失败",()->run("DiffcutTools.battle(false)","战斗",TOOLS))));
    }

    void reloadMaps() {
        if(web==null) return;
        run("JSON.stringify(DiffcutTools.maps())","地图",TOOLS,this::fillMaps);
    }
    private void fillMaps(String text) {
        if(text==null || text.isEmpty() || text.equals("null")) { status.setText("尚未进入游戏"); return; }
        try {
            org.json.JSONArray list=new org.json.JSONArray(text);
            allIds.clear(); allNames.clear();
            for(int i=0;i<list.length();i++) {
                org.json.JSONObject item=list.getJSONObject(i);
                allIds.add(item.getInt("id"));
                allNames.add(item.getString("name"));
            }
        } catch(Exception e) { status.setText("地图解析失败："+e); return; }
        filterMaps(mapSearch.getText().toString());
    }
    private void filterMaps(String query) {
        mapIds.clear(); mapNames.clear();
        String q=query==null?"":query.trim().toLowerCase(java.util.Locale.ROOT);
        for(int i=0;i<allIds.size();i++) {
            String name=allNames.get(i);
            if(q.isEmpty() || name.toLowerCase(java.util.Locale.ROOT).contains(q)) {
                mapIds.add(allIds.get(i));
                mapNames.add(allIds.get(i)+" "+name);
            }
        }
        mapNames.notifyDataSetChanged();
        if(!allIds.isEmpty()) status.setText("地图："+mapIds.size()+"/"+allIds.size()+" 项");
    }
    private static String quote(String value) { return org.json.JSONObject.quote(value); }
    private static String num(EditText field) { return "Number("+quote(field.getText().toString())+")"; }
    private void run(String code,String label) { run(code,label,"",null); }
    private void run(String code,String label,String guard) { run(code,label,guard,null); }
    private void run(String code,String label,String guard,Consumer<String> done) {
        if(web==null) return;
        // Parenthesised: a bare comma expression would be parsed as extra declarators.
        web.evaluateJavascript("(function(){try{"+guard+"var r=("+code+");return encodeURIComponent(r==null?'':String(r));}"+
            "catch(e){return encodeURIComponent('ERR '+e);}})()",value->{
                String text=decode(value);
                if(done!=null) done.accept(text);
                else status.setText(label+": "+text);
            });
    }
    private static String decode(String value) {
        if(value==null) return "null";
        if(value.length()>=2 && value.charAt(0)=='"') value=value.substring(1,value.length()-1);
        return Uri.decode(value);
    }
    private TextView text(String value,int color) {
        TextView view=new TextView(activity);
        view.setText(value);
        view.setTextColor(color);
        view.setTextSize(12);
        return view;
    }
    private EditText input(String value) {
        EditText field=new EditText(activity);
        field.setText(value);
        field.setTextSize(12);
        field.setSingleLine(true);
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(activity.dp(76),-2);
        lp.setMargins(0,0,activity.dp(4),0);
        field.setLayoutParams(lp);
        return field;
    }
    private Button button(String label,Runnable action) {
        Button view=new Button(activity);
        view.setText(label);
        view.setTextSize(12);
        view.setMinWidth(0); view.setMinimumWidth(0);
        view.setPadding(activity.dp(8),0,activity.dp(8),0);
        view.setOnClickListener(v->action.run());
        return view;
    }
    private Spinner spinner(String[] items) {
        Spinner view=new Spinner(activity);
        ArrayAdapter<String> adapter=new ArrayAdapter<>(activity,android.R.layout.simple_spinner_item,items);
        adapter.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);
        view.setAdapter(adapter);
        return view;
    }
    private CheckBox check(String label) {
        CheckBox view=new CheckBox(activity);
        view.setText(label);
        view.setTextColor(Color.WHITE);
        view.setTextSize(12);
        return view;
    }
    private LinearLayout row(String label,View... views) {
        LinearLayout box=new LinearLayout(activity);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setPadding(0,activity.dp(4),0,activity.dp(4));
        box.addView(text(label,0xbbffffff));
        LinearLayout line=new LinearLayout(activity);
        line.setOrientation(LinearLayout.HORIZONTAL);
        for(View view:views) {
            LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(0,-2,1);
            if(view instanceof CheckBox) lp=new LinearLayout.LayoutParams(-2,-2);
            line.addView(view,lp);
        }
        box.addView(line);
        return box;
    }
}
