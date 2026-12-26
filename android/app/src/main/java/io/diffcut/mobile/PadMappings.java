package io.diffcut.mobile;

import android.app.Activity;
import android.app.AlertDialog;
import android.widget.*;

/** Browser keyCode values, not android.view.KeyEvent constants. */
final class PadMappings {
    interface Selection { void pick(String name,int code); }
    private final Activity activity;
    private final Selection selection;
    private final LinearLayout table;
    private final AlertDialog dialog;

    static void show(Activity activity,Selection selection,Runnable manual) {
        new PadMappings(activity,selection,manual).dialog.show();
    }
    private PadMappings(Activity activity,Selection selection,Runnable manual) {
        this.activity=activity;this.selection=selection;
        ScrollView scroll=new ScrollView(activity);
        table=new LinearLayout(activity);table.setOrientation(LinearLayout.VERTICAL);
        int inset=Math.round(16*activity.getResources().getDisplayMetrics().density);
        table.setPadding(inset,0,inset,inset);scroll.addView(table);
        AlertDialog.Builder builder=new AlertDialog.Builder(activity).setTitle("按键映射 · 网页键码")
            .setView(scroll).setNegativeButton("取消",null);
        if(manual!=null)builder.setNeutralButton("手动输入",(d,i)->manual.run());
        dialog=builder.create();
        section("RPG Maker 常用 · 具体功能由游戏决定");
        row(3,new String[]{"Z 确认","X 取消","Shift 加速","Enter 确认","Esc 菜单","空格 确认",
            "Q 上页","W 下页","Ctrl","Tab","PgUp","PgDn"},new int[]{90,88,16,13,27,32,81,87,17,9,33,34});
        section("方向与编辑");
        row(4,new String[]{"↑","↓","←","→","退格","删除","Home","End"},new int[]{38,40,37,39,8,46,36,35});
        range("字母",65,26,6);range("数字",48,10,5);range("功能键",112,12,4);
    }
    private void section(String title){
        TextView header=new TextView(activity);header.setText(title);header.setTextSize(14);
        header.setPadding(0,12,0,6);table.addView(header);
    }
    private void range(String title,int first,int count,int columns){
        section(title);
        String[] labels=new String[count];int[] codes=new int[count];
        for(int i=0;i<count;i++){
            codes[i]=first+i;labels[i]=first==112?"F"+(i+1):String.valueOf((char)codes[i]);
        }
        row(columns,labels,codes);
    }
    private void row(int columns,String[] labels,int[] codes){
        for(int i=0;i<labels.length;i+=columns){
            LinearLayout line=new LinearLayout(activity);line.setWeightSum(columns);table.addView(line,-1,-2);
            for(int n=i;n<Math.min(i+columns,labels.length);n++){
                String label=labels[n];int code=codes[n];
                Button b=new Button(activity);b.setAllCaps(false);b.setTextSize(14);b.setPadding(0,0,0,0);
                b.setText(label+"\n"+code);
                b.setOnClickListener(v->{dialog.dismiss();selection.pick(label.split(" ")[0],code);});
                line.addView(b,new LinearLayout.LayoutParams(0,-2,1));
            }
        }
    }
}
