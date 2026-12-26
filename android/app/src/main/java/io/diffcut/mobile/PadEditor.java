package io.diffcut.mobile;

import android.app.*;
import android.content.*;
import android.graphics.Color;
import android.net.Uri;
import android.os.Bundle;
import android.text.InputFilter;
import android.text.TextUtils;
import android.view.*;
import android.view.inputmethod.EditorInfo;
import android.widget.*;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import org.json.*;

/** Edits a private draft. The global profile and individual game overrides are independent. */
public final class PadEditor extends Activity implements GamePad.Listener {
    private String id;
    private boolean shared, inherited;
    private GamePad pad;
    private JSONObject profile;
    private String openedProfile;
    private TextView caption;
    private PadPresets presets;
    private int dp(int n){return Math.round(n*getResources().getDisplayMetrics().density);}
    private void notice(String message){Toast.makeText(this,message,Toast.LENGTH_LONG).show();}
    private JSONArray list(){return profile.optJSONArray("elements");}
    private void action(LinearLayout bar,String label,boolean primary,Runnable task){
        TextView b=new TextView(this);b.setText(label);b.setTextColor(Color.WHITE);b.setGravity(Gravity.CENTER);
        b.setTextSize(14);b.setMinWidth(dp(48));b.setMinHeight(dp(48));b.setPadding(dp(9),0,dp(9),0);
        b.setBackground(PanelDialog.feedback(this,primary?PanelDialog.ACCENT:0xff302743));
        b.setFocusable(true);b.setOnClickListener(v->task.run());
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(-2,-2);lp.leftMargin=dp(5);bar.addView(b,lp);
    }
    @Override public void onWindowFocusChanged(boolean focus){
        super.onWindowFocusChanged(focus);
        if(focus)getWindow().getDecorView().setSystemUiVisibility(5894);
    }
    @Override protected void onCreate(Bundle state){
        super.onCreate(state);id=getIntent().getStringExtra("id");
        shared=PadConfig.GLOBAL.equals(id);
        if(!shared && (id==null||!id.matches("[0-9a-f]{32}"))){finish();return;}
        presets=new PadPresets(this);
        LinearLayout root=new LinearLayout(this);root.setOrientation(LinearLayout.VERTICAL);root.setBackgroundColor(0xff13101d);
        LinearLayout bar=new LinearLayout(this);bar.setGravity(Gravity.CENTER_VERTICAL);bar.setBackgroundColor(0xff201a30);
        bar.setPadding(dp(7),dp(4),dp(12),dp(4));root.addView(bar,-1,-2);
        action(bar,"返回",false,this::onBackPressed);
        LinearLayout title=new LinearLayout(this);title.setOrientation(LinearLayout.VERTICAL);title.setPadding(dp(10),0,dp(4),0);
        bar.addView(title,new LinearLayout.LayoutParams(0,-2,1));
        TextView heading=new TextView(this);heading.setText(shared?"全局按键":"游戏按键");heading.setTextColor(Color.WHITE);
        heading.setTextSize(16);heading.setSingleLine(true);heading.setEllipsize(TextUtils.TruncateAt.END);title.addView(heading);
        caption=new TextView(this);caption.setTextSize(12);caption.setTextColor(0xffc4b4df);caption.setSingleLine(true);
        caption.setEllipsize(TextUtils.TruncateAt.END);title.addView(caption);
        action(bar,"控件",false,this::controls);
        action(bar,"预设",false,this::showPresets);
        action(bar,"更多",false,this::more);
        action(bar,"保存",true,this::save);
        FrameLayout stage=new FrameLayout(this),canvas=new FrameLayout(this);
        root.addView(stage,new LinearLayout.LayoutParams(-1,0,1));
        canvas.setBackground(PanelDialog.round(this,0xff252036,10));canvas.setClipToOutline(true);
        stage.addView(canvas,new FrameLayout.LayoutParams(1,1,Gravity.CENTER));pad=new GamePad(canvas,true,this);
        stage.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob)->{
            // Fit the gameplay aspect ratio inside a separate preview, not under any toolbar.
            int w=root.getWidth(),h=root.getHeight();
            if(w==0 || h==0 || r-l<=dp(16) || b-t<=dp(12))return;
            float scale=Math.min((r-l-dp(16))/(float)w,(b-t-dp(12))/(float)h);
            FrameLayout.LayoutParams lp=(FrameLayout.LayoutParams)canvas.getLayoutParams();
            int width=Math.max(1,Math.round(w*scale)),height=Math.max(1,Math.round(h*scale));
            if(lp.width!=width || lp.height!=height){
                pad.previewScale=scale;lp.width=width;lp.height=height;canvas.setLayoutParams(lp);
            }
        });
        TextView hint=new TextView(this);hint.setText("拖动调整位置 · 点按编辑 · 重叠时从「控件」选择");
        hint.setTextSize(12);hint.setTextColor(0xffbdb1d4);hint.setGravity(Gravity.CENTER);
        hint.setPadding(dp(8),0,dp(8),dp(5));root.addView(hint,-1,-2);
        setContentView(root);
        inherited=!shared && PadConfig.stored(this,id)==null;
        profile=PadConfig.load(this,id);
        openedProfile=profile.toString();
        if(state!=null)try{profile=new JSONObject(state.getString("draft"));}catch(Exception ignored){}
        render();
    }
    @Override protected void onSaveInstanceState(Bundle state){super.onSaveInstanceState(state);state.putString("draft",profile.toString());}
    @Override public void onBackPressed(){
        if(openedProfile.equals(profile.toString())){finish();return;}
        new AlertDialog.Builder(this).setMessage("放弃未保存的布局修改？").setNegativeButton("继续编辑",null)
            .setPositiveButton("放弃",(d,i)->finish()).show();
    }
    private void render(){
        String scope=shared?"应用到未设独立布局的游戏":inherited?"当前跟随全局 · 保存后独立":"仅应用到本游戏";
        caption.setText(scope+" · "+list().length()+" 个控件");
        pad.show(profile);
    }
    private void controls(){
        new AlertDialog.Builder(this).setTitle("控件").setItems(new String[]{"编辑已有控件","添加按键","添加摇杆"},
            (d,i)->{if(i==0)choose();else add(i==2);}).setNegativeButton("关闭",null).show();
    }
    private void more(){
        List<String> labels=new ArrayList<>();List<Runnable> actions=new ArrayList<>();
        labels.add("布局与振动");actions.add(()->edit(-1));
        labels.add("导入 JSON");actions.add(()->startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT).setType("*/*").addCategory(Intent.CATEGORY_OPENABLE),1));
        labels.add("导出当前草稿");actions.add(()->startActivityForResult(new Intent(Intent.ACTION_CREATE_DOCUMENT).setType("application/json").addCategory(Intent.CATEGORY_OPENABLE).putExtra(Intent.EXTRA_TITLE,"Diffcut-pad.json"),2));
        if(!shared){labels.add("跟随全局");actions.add(this::follow);}
        new AlertDialog.Builder(this).setTitle("布局选项").setItems(labels.toArray(new String[0]),(d,i)->actions.get(i).run())
            .setNegativeButton("关闭",null).show();
    }
    private void showPresets(){
        PanelDialog dialog=new PanelDialog(this,"关闭");
        LinearLayout own=dialog.page("我的预设");
        dialog.link(own,"＋ 将草稿另存为预设","保存副本，不切换游戏正在使用的布局",()->{dialog.dismiss();namePreset(null);});
        for(PadPresets.Entry entry:presets.entries()){
            dialog.link(own,entry.name,entry.profile.optJSONArray("elements").length()+" 个控件 · 载入或管理",
                ()->{dialog.dismiss();managePreset(entry);});
        }
        LinearLayout built=dialog.page("内置布局");
        dialog.link(built,"恢复出厂默认","载入默认布局到草稿，点击保存后生效",()->{dialog.dismiss();replace(PadConfig.defaults(this));});
        for(int i=0;i<PadConfig.PRESETS.length;i++){
            final int index=i;
            dialog.link(built,PadConfig.PRESETS[i],"",()->{dialog.dismiss();replace(PadConfig.preset(index));});
        }
        dialog.show();
    }
    private void managePreset(PadPresets.Entry entry){
        new AlertDialog.Builder(this).setTitle(entry.name).setItems(new String[]{"载入到草稿","用当前草稿覆盖","重命名","删除预设"},(d,i)->{
            if(i==0)replace(entry.profile);
            else if(i==2)namePreset(entry);
            else new AlertDialog.Builder(this).setTitle(i==1?"覆盖预设？":"删除预设？")
                .setMessage("只修改「"+entry.name+"」预设，不影响已保存的游戏布局。")
                .setNegativeButton("取消",null).setPositiveButton(i==1?"覆盖":"删除",(confirm,which)->{
                    try {
                        if(i==1)presets.save(entry,entry.name,profile);else presets.delete(entry);
                        notice(i==1?"预设已覆盖":"预设已删除");showPresets();
                    }catch(Exception e){notice(e.getMessage());}
                }).show();
        }).setNegativeButton("返回预设",(d,i)->showPresets()).show();
    }
    private void namePreset(PadPresets.Entry entry){
        EditText field=new EditText(this);field.setSingleLine(true);field.setHint("例如：双手操作");
        field.setImeOptions(EditorInfo.IME_ACTION_DONE|EditorInfo.IME_FLAG_NO_EXTRACT_UI);
        field.setFilters(new InputFilter[]{new InputFilter.LengthFilter(32)});
        field.setText(entry==null?"":entry.name);field.selectAll();
        LinearLayout box=new LinearLayout(this);box.setPadding(dp(24),dp(8),dp(24),0);box.addView(field,-1,-2);
        AlertDialog dialog=new AlertDialog.Builder(this).setTitle(entry==null?"另存为预设":"重命名预设").setView(box)
            .setNegativeButton("取消",null).setPositiveButton("保存",null).create();
        field.requestFocus();dialog.getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_STATE_ALWAYS_VISIBLE);
        dialog.show();dialog.getButton(DialogInterface.BUTTON_POSITIVE).setOnClickListener(v->{
            try {
                presets.save(entry,field.getText().toString(),entry==null?profile:entry.profile);
                dialog.dismiss();notice("预设已保存");showPresets();
            }catch(Exception e){field.setError(e.getMessage());}
        });
        field.setOnEditorActionListener((v,action,event)->{
            if(action!=EditorInfo.IME_ACTION_DONE)return false;
            dialog.getButton(DialogInterface.BUTTON_POSITIVE).performClick();return true;
        });
    }
    private void follow(){
        new AlertDialog.Builder(this).setTitle("跟随全局按键？")
            .setMessage("放弃当前草稿，移除本游戏的独立布局。今后全局按键的修改也会在此生效。")
            .setNegativeButton("取消",null).setPositiveButton("确认跟随",(d,i)->{
                if(!getSharedPreferences("controls",0).edit().remove(id).commit()){notice("保存失败");return;}
                setResult(RESULT_OK);finish();
            }).show();
    }
    private void save(){
        try {
            String json=PadConfig.snapshot(profile);
            SharedPreferences.Editor prefs=getSharedPreferences("controls",0).edit().putString(id,json);
            if(!prefs.commit())throw new IOException("保存失败");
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
        if(list().length()==0){notice("还没有控件，请先添加按键或摇杆");return;}
        String[] labels=new String[list().length()];
        for(int i=0;i<labels.length;i++){
            JSONObject item=list().optJSONObject(i);
            labels[i]=(i+1)+"   ·   "+("stick".equals(item.optString("type"))?"摇杆":item.optString("name")+"   /   "+item.optInt("keyCode"));
        }
        new AlertDialog.Builder(this).setTitle("全部控件").setItems(labels,(d,i)->edit(i)).show();
    }
    private void add(boolean stick){
        if(list().length()>=PadConfig.MAX){notice("最多 64 个控件");return;}
        if(stick)createControl("",0);
        else PadMappings.show(this,this::createControl,()->createControl("Z",90));
    }
    private void createControl(String name,int code){
        try {
            double x=.5,y=.68;
            // Start successive buttons in free positions rather than stacking them.
            if(code!=0)for(int i=0;i<12;i++) {
                double left=.36+(i%4)*.11,top=.70+(i/4)*.14;
                boolean free=true;
                for(int k=0;k<list().length();k++) {
                    JSONObject e=list().getJSONObject(k);
                    double r=("stick".equals(e.getString("type"))?2.65:1)*e.getDouble("scale");
                    if(Math.abs(left-e.getDouble("x"))<.05*(1+r) && Math.abs(top-e.getDouble("y"))<.067*(1+r)){free=false;break;}
                }
                if(free){x=left;y=top;break;}
            }
            form(list().length(),PadConfig.element(name,code,x,y));
        }catch(JSONException e){notice(e.getMessage());}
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
            Button pick=new Button(this);fields.addView(pick);
            if(stick){
                pick.setText("摇杆映射 · 方向键 / WASD");
                pick.setOnClickListener(v->new AlertDialog.Builder(this).setTitle("摇杆映射")
                    .setItems(new String[]{"方向键 ↑ ↓ ← →","W / S / A / D"},(d,i)->{
                        int[] codes=i==0?new int[]{38,40,37,39}:new int[]{87,83,65,68};
                        for(int n=0;n<4;n++)inputs.get(PadConfig.directions[n]).setText(String.valueOf(codes[n]));
                        pick.setText(i==0?"摇杆映射 · 方向键":"摇杆映射 · WASD");
                    }).show());
            }else{
                Collections.addAll(specs,"name:按键名称","keyCode:网页键码 (1–255)");
                pick.setText("选择按键映射");
                pick.setOnClickListener(v->PadMappings.show(this,(label,key)->{
                    inputs.get("name").setText(label);inputs.get("keyCode").setText(String.valueOf(key));
                },null));
            }
            Collections.addAll(specs,"scale:大小倍数 (0.25–4)","alpha:背景不透明度 (0–1)","backgroundColor:背景色 #RRGGBB","foregroundColor:前景色 #RRGGBB","x:水平中心 (0–1)","y:垂直中心 (0–1)","vibrate:启用振动");
            if(stick)Collections.addAll(specs,"up:上键码","down:下键码","left:左键码","right:右键码","fourWayMode:四方向（关闭为八方向）","autoCenter:以触点为中心","centerCircle:显示摇杆中心","deadzone:死区比例 (0–0.95)","deadzoneColor:死区颜色");
        }
        for(String spec:specs){
            String[] pair=spec.split(":",2);String k=pair[0];
            if(Arrays.asList("vibrate","fourWayMode","autoCenter","centerCircle").contains(k)){
                CheckBox b=new CheckBox(this);b.setText(pair[1]);b.setChecked(source.optBoolean(k,k.equals("fourWayMode")||k.equals("centerCircle")));fields.addView(b);toggles.put(k,b);
            } else {
                LinearLayout row=new LinearLayout(this);row.setGravity(Gravity.CENTER_VERTICAL);
                TextView label=new TextView(this);label.setText(pair[1]);label.setPadding(0,0,dp(12),0);
                row.addView(label,new LinearLayout.LayoutParams(0,-2,1));
                EditText f=new EditText(this);f.setSingleLine();f.setSelectAllOnFocus(true);
                f.setId(View.generateViewId());label.setLabelFor(f.getId());
                JSONObject obj=Arrays.asList(PadConfig.directions).contains(k)?source.optJSONObject("maps"):source;
                f.setText(obj.optString(k,k.startsWith("vibrate")?"0":""));inputs.put(k,f);row.addView(f,new LinearLayout.LayoutParams(0,-2,1));fields.addView(row,-1,-2);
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
