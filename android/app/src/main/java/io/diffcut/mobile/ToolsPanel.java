package io.diffcut.mobile;

import android.view.ContextThemeWrapper;
import android.net.Uri;
import android.view.View;

import android.widget.*;

import java.util.ArrayList;
import java.util.List;
import java.util.function.Consumer;

/** Native in-game modification panel; game DOM layers cannot cover it. */
final class ToolsPanel extends LinearLayout {
    private static final String GAME="if(!window.$gameParty)return encodeURIComponent('尚未进入游戏');";
    private static final String TOOLS="if(!window.DiffcutTools)return encodeURIComponent('修改工具未加载');";
    private final PlayerActivity activity;
    private final GameScript web;
    private final TextView status;
    private final Switch clickToMove;
    private boolean displayedClickToMove, syncingClickToMove, pendingClickToMove;
    private final LinearLayout body;
    private final List<Integer> mapIds=new ArrayList<>();
    private final List<Integer> allIds=new ArrayList<>();
    private final List<String> allNames=new ArrayList<>();
    private final EditText mapSearch;
    private final ArrayAdapter<String> mapNames;
    private final Spinner autoSaveSelect;
    private final ArrayAdapter<String> autoSaveNames;
    private final Button autoSaveLoad;
    private final List<String> autoSaveFiles=new ArrayList<>();

    ToolsPanel(PlayerActivity activity,GameScript web) {
        super(new ContextThemeWrapper(activity,android.R.style.Theme_Material_Light_NoActionBar));
        this.activity=activity; this.web=web;
        setOrientation(VERTICAL);setPadding(activity.dp(18),activity.dp(8),activity.dp(18),0);
        setFocusableInTouchMode(true);setDescendantFocusability(FOCUS_BEFORE_DESCENDANTS);
        status=text("进入游戏后可用",PanelDialog.ACCENT);status.setMinHeight(activity.dp(34));
        status.setGravity(android.view.Gravity.CENTER_VERTICAL);status.setMaxLines(2);
        addView(status,-1,-2);
        ScrollView scroll=new ScrollView(getContext());scroll.setOverScrollMode(OVER_SCROLL_NEVER);
        addView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        body=new LinearLayout(getContext());body.setOrientation(VERTICAL);scroll.addView(body);
        mapNames=new ArrayAdapter<>(getContext(),android.R.layout.simple_spinner_item,new ArrayList<>());
        mapNames.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);

        clickToMove=new Switch(getContext());clickToMove.setText("点击后移动");
        clickToMove.setTextColor(PanelDialog.INK);clickToMove.setEnabled(false);
        clickToMove.setOnCheckedChangeListener((v,on)->{
            if(syncingClickToMove)return;
            pendingClickToMove=true;clickToMove.setEnabled(false);
            run("DiffcutTools.setClickToMove("+on+")","点击后移动",TOOLS,text->{
                pendingClickToMove=false;
                if(!"true".equals(text) && !"false".equals(text)) {
                    showClickToMove(displayedClickToMove,false);
                    status.setText("当前场景无法设置点击后移动，请重新打开修改工具");
                    return;
                }
                boolean applied=Boolean.parseBoolean(text);
                activity.rememberClickToMove(web,applied);
                showClickToMove(applied,true);
                status.setText(applied?"已开启点击后移动":"已关闭点击后移动，仍可用方向键或摇杆");
            });
        });
        final CheckBox autoSave=check("启用");
        final EditText autoSaveMinutes=input("5");
        autoSaveMinutes.setInputType(android.text.InputType.TYPE_CLASS_NUMBER);
        final EditText autoSaveLimit=input("20");
        autoSaveLimit.setInputType(android.text.InputType.TYPE_CLASS_NUMBER);
        autoSaveLimit.setHint("上限");
        autoSave.setChecked(activity.autoSaveEnabled());
        autoSaveMinutes.setText(String.valueOf(activity.autoSaveMinutes()));
        autoSaveLimit.setText(String.valueOf(activity.autoSaveLimit()));
        final boolean[] syncingAutoSave={false};
        final Runnable applyAutoSave=()->{
            if(syncingAutoSave[0]) return;
            int minutes=parseMinutes(autoSaveMinutes.getText().toString());
            int limit=parseLimit(autoSaveLimit.getText().toString());
            if(minutes<1) { status.setText("自动存档分钟数需为 1-1440"); return; }
            if(limit<1) { status.setText("自动存档上限需为 1-200"); return; }
            boolean enabled=autoSave.isChecked();
            activity.rememberAutoSave(enabled,minutes,limit);
            run("DiffcutTools.setAutoSave("+enabled+","+minutes+")","自动存档",TOOLS,text->{
                if(text!=null && text.startsWith("ERR")) status.setText("自动存档设置失败："+text);
                else status.setText(enabled?"自动存档已开启，每 "+minutes+" 分钟，保留 "+limit+" 份":"自动存档已关闭");
            });
        };
        autoSave.setOnCheckedChangeListener((v,on)->{ if(!syncingAutoSave[0]) applyAutoSave.run(); });
        autoSaveMinutes.addTextChangedListener(new android.text.TextWatcher() {
            public void afterTextChanged(android.text.Editable value) { if(!syncingAutoSave[0]) applyAutoSave.run(); }
            public void beforeTextChanged(CharSequence value,int start,int count,int after) { }
            public void onTextChanged(CharSequence value,int start,int before,int count) { }
        });
        autoSaveLimit.addTextChangedListener(new android.text.TextWatcher() {
            public void afterTextChanged(android.text.Editable value) { if(!syncingAutoSave[0]) applyAutoSave.run(); }
            public void beforeTextChanged(CharSequence value,int start,int count,int after) { }
            public void onTextChanged(CharSequence value,int start,int before,int count) { }
        });
        body.addView(row("自动存档（间隔分钟 / 数量上限）",autoSave,autoSaveMinutes,autoSaveLimit));

        autoSaveNames=new ArrayAdapter<>(getContext(),android.R.layout.simple_spinner_item,new ArrayList<>());
        autoSaveNames.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);
        autoSaveSelect=new Spinner(getContext()); autoSaveSelect.setAdapter(autoSaveNames);
        autoSaveLoad=button("载入",()->loadAutoSave());
        body.addView(row("载入自动存档",autoSaveSelect,autoSaveLoad));
        refreshAutoSaves();

        body.addView(row("地图操作 · 仅影响点击地面寻路",clickToMove));

        final EditText gold=input("999999");
        body.addView(row("金钱",gold,
            button("设置金钱",()->run("$gameParty._gold="+num(gold)+",$gameParty._gold","金钱",GAME))));

        final EditText speed=input("1");
        final CheckBox noclip=check("穿墙");
        noclip.setOnCheckedChangeListener((b,on)->run("DiffcutTools.setNoclip("+on+")","穿墙",TOOLS));
        body.addView(row("移动与游戏速度",noclip,speed,
            button("应用速度",()->run("DiffcutTools.setSpeed("+num(speed)+")","速度",TOOLS))));

        final Spinner maps=new Spinner(getContext());
        maps.setAdapter(mapNames);
        mapSearch=input("");
        mapSearch.setHint("输入地图名称");
        mapSearch.addTextChangedListener(new android.text.TextWatcher() {
            public void afterTextChanged(android.text.Editable value) { filterMaps(value.toString()); }
            public void beforeTextChanged(CharSequence value,int start,int count,int after) { }
            public void onTextChanged(CharSequence value,int start,int before,int count) { }
        });
        body.addView(row("地图传送",mapSearch));
        body.addView(row("目标地图",maps));

        final EditText mapX=input("8"), mapY=input("8");
        body.addView(row("传送坐标 X / Y",mapX,mapY,
            button("传送",()->{
                if(mapIds.isEmpty()) { status.setText("请先选择地图"); return; }
                int id=mapIds.get(Math.min(mapIds.size()-1,Math.max(0,maps.getSelectedItemPosition())));
                run("DiffcutTools.teleport("+id+","+num(mapX)+","+num(mapY)+")","传送",GAME);
            })));
        body.addView(row("战斗",
            button("一键胜利",()->run("DiffcutTools.battle(true)","战斗",TOOLS)),
            button("一键失败",()->run("DiffcutTools.battle(false)","战斗",TOOLS))));
    }

    void reloadMaps() {
        requestFocus();
        if(web==null) return;
        if(!pendingClickToMove){
            clickToMove.setEnabled(false);
            run("DiffcutTools.getClickToMove()","点击后移动",TOOLS,text->{
                boolean supported="true".equals(text) || "false".equals(text);
                showClickToMove(supported?Boolean.parseBoolean(text):displayedClickToMove,supported);
            });
        }
        run("JSON.stringify(DiffcutTools.maps())","地图",TOOLS,this::fillMaps);
        refreshAutoSaves();
    }
    private void refreshAutoSaves() {
        autoSaveFiles.clear(); autoSaveNames.clear();
        try {
            String text=activity.autoSaveStore()==null?"[]":activity.autoSaveStore().list();
            org.json.JSONArray list=new org.json.JSONArray(text);
            java.text.SimpleDateFormat format=new java.text.SimpleDateFormat("MM-dd HH:mm:ss",java.util.Locale.getDefault());
            for(int i=0;i<list.length();i++) {
                org.json.JSONObject item=list.getJSONObject(i);
                String name=item.optString("name","");
                if(name.isEmpty()) continue;
                autoSaveFiles.add(name);
                autoSaveNames.add(format.format(new java.util.Date(item.optLong("time",0))));
            }
        } catch(Exception ignored) { }
        if(autoSaveFiles.isEmpty()) autoSaveNames.add("（暂无自动存档）");
        autoSaveNames.notifyDataSetChanged();
        if(autoSaveLoad!=null) autoSaveLoad.setEnabled(!autoSaveFiles.isEmpty());
    }
    private void loadAutoSave() {
        int position=autoSaveSelect.getSelectedItemPosition();
        if(autoSaveFiles.isEmpty() || position<0 || position>=autoSaveFiles.size()) {
            status.setText("暂无自动存档");
            return;
        }
        String name=autoSaveFiles.get(position);
        run("DiffcutTools.loadAutoSave("+quote(name)+")","载入自动存档",TOOLS,text->{
            if("ok".equals(text)) { status.setText("已载入自动存档"); reloadMaps(); }
            else status.setText("载入自动存档失败："+text);
        });
    }
    private void showClickToMove(boolean on,boolean enabled) {
        syncingClickToMove=true;displayedClickToMove=on;clickToMove.setChecked(on);syncingClickToMove=false;
        clickToMove.setEnabled(enabled);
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
    private static int parseMinutes(String value) {
        try {
            int n=Integer.parseInt(value.trim());
            return n>=1 && n<=1440?n:0;
        } catch(Exception ignored) { return 0; }
    }
    private static int parseLimit(String value) {
        try {
            int n=Integer.parseInt(value.trim());
            return n>=1 && n<=200?n:0;
        } catch(Exception ignored) { return 0; }
    }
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
        TextView view=new TextView(getContext());
        view.setText(value);
        view.setTextColor(color);
        view.setTextSize(14);
        return view;
    }
    private EditText input(String value) {
        EditText field=new EditText(getContext());
        field.setText(value);
        field.setTextSize(14);
        field.setSingleLine(true);field.setSelectAllOnFocus(true);
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(activity.dp(76),-2);
        lp.setMargins(0,0,activity.dp(4),0);
        field.setLayoutParams(lp);
        return field;
    }
    private Button button(String label,Runnable action) {
        Button view=new Button(getContext());
        view.setText(label);
        view.setTextSize(14);
        view.setBackground(PanelDialog.feedback(getContext(),PanelDialog.TINT));
        view.setTextColor(PanelDialog.ACCENT);view.setMinHeight(activity.dp(46));
        view.setMinWidth(0); view.setMinimumWidth(0);
        view.setPadding(activity.dp(8),0,activity.dp(8),0);
        view.setOnClickListener(v->action.run());
        return view;
    }
    private CheckBox check(String label) {
        CheckBox view=new CheckBox(getContext());
        view.setText(label);
        view.setTextColor(PanelDialog.INK);view.setPadding(0,0,activity.dp(12),0);
        view.setTextSize(14);
        return view;
    }
    private LinearLayout row(String label,View... views) {
        LinearLayout box=new LinearLayout(activity);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setPadding(0,activity.dp(4),0,activity.dp(4));
        TextView heading=text(label,PanelDialog.INK);heading.setTypeface(android.graphics.Typeface.DEFAULT_BOLD);
        heading.setPadding(0,activity.dp(6),0,activity.dp(4));box.addView(heading);
        LinearLayout line=new LinearLayout(activity);
        line.setOrientation(LinearLayout.HORIZONTAL);
        for(View view:views) {
            LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(0,-2,1);
            if(view instanceof CheckBox) lp=new LinearLayout.LayoutParams(-2,-2);
            if(line.getChildCount()>0)lp.leftMargin=activity.dp(8);
            view.setMinimumHeight(activity.dp(46));line.addView(view,lp);
        }
        box.addView(line);
        return box;
    }
}
