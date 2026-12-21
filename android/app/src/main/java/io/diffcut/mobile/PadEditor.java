package io.diffcut.mobile;

import android.app.*;
import android.content.*;
import android.graphics.Color;
import android.net.Uri;
import android.os.Bundle;
import android.view.*;
import android.widget.*;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import org.json.*;

/** Edits a private draft. Only Save commits to the selected game. */
public final class PadEditor extends Activity implements GamePad.Listener {
    private String id;
    private GamePad pad;
    private JSONObject profile;
    private TextView caption;
    private LinearLayout tools;
    private int dp(int n){return Math.round(n*getResources().getDisplayMetrics().density);}
    private void notice(String message){Toast.makeText(this,message,Toast.LENGTH_LONG).show();}
    private JSONArray list(){return profile.optJSONArray("elements");}
    private void button(String label,Runnable task){
        Button b=new Button(this);b.setAllCaps(false);b.setText(label);b.setTextColor(Color.WHITE);
        b.setMinWidth(0);b.setMinimumWidth(dp(56));b.setTextSize(14);b.setOnClickListener(v->task.run());tools.addView(b);
    }
    @Override public void onWindowFocusChanged(boolean focus){
        super.onWindowFocusChanged(focus);
        if(focus)getWindow().getDecorView().setSystemUiVisibility(5894);
    }
    @Override protected void onCreate(Bundle state){
        super.onCreate(state);id=getIntent().getStringExtra("id");
        if(id==null||!id.matches("[0-9a-f]{32}")){finish();return;}
        FrameLayout root=new FrameLayout(this), canvas=new FrameLayout(this); root.setBackgroundColor(0xff17132b);
        caption=new TextView(this);caption.setGravity(Gravity.CENTER);caption.setTextSize(17);caption.setTextColor(0xffc4b4f1);
        root.addView(caption,new FrameLayout.LayoutParams(-1,-2,Gravity.CENTER));
        root.addView(canvas,new FrameLayout.LayoutParams(-1,-1));pad=new GamePad(canvas,true,this);
        HorizontalScrollView scroller=new HorizontalScrollView(this);scroller.setBackgroundColor(0xdd352759);
        tools=new LinearLayout(this);scroller.addView(tools);root.addView(scroller,new FrameLayout.LayoutParams(-2,-2,Gravity.TOP|Gravity.CENTER_HORIZONTAL));
        button("保存",this::save);button("＋ 按键",()->add(false));button("＋ 摇杆",()->add(true));button("控件列表",this::choose);
        button("导入",()->startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT).setType("*/*").addCategory(Intent.CATEGORY_OPENABLE),1));
        button("导出",()->startActivityForResult(new Intent(Intent.ACTION_CREATE_DOCUMENT).setType("application/json").addCategory(Intent.CATEGORY_OPENABLE).putExtra(Intent.EXTRA_TITLE,"Diffcut-pad.json"),2));
        button("属性",()->edit(-1));button("重置",()->replace(PadConfig.defaults()));button("取消",this::onBackPressed);
        setContentView(root);
        profile=PadConfig.load(this,id);
        if(state!=null)try{profile=new JSONObject(state.getString("draft"));}catch(Exception ignored){}
        render();
    }
    @Override protected void onSaveInstanceState(Bundle state){super.onSaveInstanceState(state);state.putString("draft",profile.toString());}
    @Override public void onBackPressed(){new AlertDialog.Builder(this).setMessage("放弃未保存的布局修改？").setNegativeButton("继续编辑",null).setPositiveButton("放弃",(d,i)->finish()).show();}
    private void render(){
        caption.setText(profile.optString("name","按键布局")+"   /   "+list().length()+" 个控件\n拖动定位 · 点按编辑 · 保存后对本游戏生效");
        pad.show(profile);
    }
    private void save(){
        try {
            PadConfig.validate(profile);
            if(!getSharedPreferences("controls",0).edit().putString(id,profile.toString()).commit())throw new IOException("保存失败");
            setResult(RESULT_OK);finish();
        } catch(Exception e){notice(e.getMessage());}
    }
    private void replace(JSONObject obj){
        new AlertDialog.Builder(this).setTitle("替换当前草稿？").setMessage(obj.optString("name","布局")+" · "+obj.optJSONArray("elements").length()+" 个控件。保存后才会用于游戏。")
            .setPositiveButton("使用布局",(d,i)->{profile=obj;render();}).setNegativeButton("取消",null).show();
    }
    @Override protected void onActivityResult(int request,int result,Intent data){
        super.onActivityResult(request,result,data);if(result!=RESULT_OK||data==null||data.getData()==null)return;
        Uri uri=data.getData();final String json=profile.toString();
        new Thread(()->{
            try {
                if(request==1){
                    try(InputStream in=getContentResolver().openInputStream(uri)){
                        JSONObject obj=PadConfig.read(in);
                        runOnUiThread(()->{if(!isDestroyed()&&!isFinishing())replace(obj);});
                    }
                } else if(request==2){
                    try(OutputStream out=getContentResolver().openOutputStream(uri,"wt")){
                        if(out==null)throw new IOException("无法写入文件");
                        out.write(json.getBytes(StandardCharsets.UTF_8));
                    }
                    runOnUiThread(()->notice("已导出当前布局"));
                }
            } catch(Exception e){runOnUiThread(()->notice("布局操作失败："+e.getMessage()));}
        },"pad-json").start();
    }
    private void choose(){
        String[] labels=new String[list().length()];
        for(int i=0;i<labels.length;i++){
            JSONObject item=list().optJSONObject(i);
            labels[i]=(i+1)+"   ·   "+("stick".equals(item.optString("type"))?"摇杆":item.optString("name")+"   /   "+item.optInt("keyCode"));
        }
        new AlertDialog.Builder(this).setTitle("全部控件").setItems(labels,(d,i)->edit(i)).show();
    }
    private void add(boolean stick){
        if(list().length()>=PadConfig.MAX){notice("最多 64 个控件");return;}
        try { form(list().length(),PadConfig.element("Z",stick?0:90,.5,.66)); }catch(JSONException e){notice(e.getMessage());}
    }
    @Override public void key(int code,boolean down) { }
    @Override public void edit(int index){form(index,index<0?profile:list().optJSONObject(index));}
    private void form(int index,JSONObject source){
        boolean global=index<0, stick="stick".equals(source.optString("type")),fresh=index==list().length();
        LinearLayout fields=new LinearLayout(this);fields.setOrientation(LinearLayout.VERTICAL);fields.setPadding(dp(24),dp(8),dp(24),dp(8));
        ScrollView scroll=new ScrollView(this);scroll.addView(fields);
        Map<String,EditText> inputs=new LinkedHashMap<>();Map<String,CheckBox> toggles=new LinkedHashMap<>();
        ArrayList<String> specs=new ArrayList<>();
        if(global)Collections.addAll(specs,"name:布局名称","description:布局说明","vibrateMSDown:按下时长 ms (0–500)","vibrateAMPDown:按下强度 (0–255)","vibrateMSUp:松开时长 ms (0–500)","vibrateAMPUp:松开强度 (0–255)");
        else {
            if(!stick)Collections.addAll(specs,"name:按键名称","keyCode:网页键码 (1–255)，Z=90，X=88，确定=13");
            Collections.addAll(specs,"scale:大小倍数 (0.25–4)","alpha:背景不透明度 (0–1)","backgroundColor:背景色 #RRGGBB","foregroundColor:前景色 #RRGGBB","x:水平中心 (0–1)","y:垂直中心 (0–1)","vibrate:启用振动");
            if(stick)Collections.addAll(specs,"up:上键码","down:下键码","left:左键码","right:右键码","fourWayMode:四方向（关闭为八方向）","autoCenter:以触点为中心","centerCircle:显示摇杆中心","deadzone:死区比例 (0–0.95)","deadzoneColor:死区颜色");
        }
        for(String spec:specs){
            String[] pair=spec.split(":",2);String k=pair[0];
            if(Arrays.asList("vibrate","fourWayMode","autoCenter","centerCircle").contains(k)){
                CheckBox b=new CheckBox(this);b.setText(pair[1]);b.setChecked(source.optBoolean(k,k.equals("fourWayMode")||k.equals("centerCircle")));fields.addView(b);toggles.put(k,b);
            } else {
                TextView label=new TextView(this);label.setText(pair[1]);fields.addView(label);
                EditText f=new EditText(this);f.setSingleLine();f.setSelectAllOnFocus(true);
                JSONObject obj=Arrays.asList(PadConfig.directions).contains(k)?source.optJSONObject("maps"):source;
                f.setText(obj.optString(k,k.startsWith("vibrate")?"0":""));inputs.put(k,f);fields.addView(f);
            }
        }
        AlertDialog.Builder b=new AlertDialog.Builder(this).setTitle(global?"布局与振动":stick?"方向摇杆":"虚拟按键").setView(scroll)
            .setNegativeButton("取消",null).setPositiveButton("应用",null);
        if(!global&&!fresh)b.setNeutralButton("删除",(d,i)->{list().remove(index);render();});
        AlertDialog dialog=b.create();dialog.show();
        dialog.getButton(DialogInterface.BUTTON_POSITIVE).setOnClickListener(v->{
            try {
                JSONObject draft=new JSONObject(profile.toString());JSONArray items=draft.getJSONArray("elements");
                JSONObject obj=global?draft:new JSONObject(source.toString());
                for(String k:inputs.keySet()){
                    String val=inputs.get(k).getText().toString().trim();
                    if(Arrays.asList(PadConfig.directions).contains(k))obj.getJSONObject("maps").put(k,Integer.parseInt(val));
                    else if(k.equals("name")||k.equals("description")||k.endsWith("Color"))obj.put(k,val);
                    else if(k.equals("keyCode")||k.startsWith("vibrate"))obj.put(k,Integer.parseInt(val));
                    else obj.put(k,Double.parseDouble(val));
                }
                for(String k:toggles.keySet())obj.put(k,toggles.get(k).isChecked());
                if(!global)items.put(index,obj);
                PadConfig.validate(draft);profile=draft;render();dialog.dismiss();
            }catch(Exception e){notice("请检查参数："+e.getMessage());}
        });
    }
}
