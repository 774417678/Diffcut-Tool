package io.diffcut.mobile;

import android.content.Context;
import android.graphics.*;
import android.view.View;

/** Scalable illustrated backdrop, independent of the game's icon. */
final class LibrarySky extends View {
    private final Paint brush=new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Path path=new Path();
    LibrarySky(Context c) { super(c); }
    private void hill(Canvas c,int color,float start,float... points) {
        path.reset(); path.moveTo(0,start);
        for(int i=0;i<points.length;i+=6) path.cubicTo(points[i],points[i+1],points[i+2],points[i+3],points[i+4],points[i+5]);
        path.lineTo(1000,400);path.lineTo(0,400);path.close();brush.setColor(color);c.drawPath(path,brush);
    }
    private void star(Canvas c,float x,float y,float r) {
        brush.setColor(0xeeffffff);path.reset();path.moveTo(x,y-r);
        path.quadTo(x,y,x+r*.78f,y);path.quadTo(x,y,x,y+r);
        path.quadTo(x,y,x-r*.78f,y);path.quadTo(x,y,x,y-r);c.drawPath(path,brush);
    }
    @Override protected void onDraw(Canvas c) {
        float w=getWidth(),h=getHeight(); if(w<=0 || h<=0)return;
        brush.setShader(new LinearGradient(0,0,w,h,new int[]{0xff393571,0xff7357bb,0xffbc8dd0},null,Shader.TileMode.CLAMP));
        c.drawRect(0,0,w,h,brush);brush.setShader(null);
        c.save();c.scale(w/1000f,h/400f);
        brush.setColor(0x2affffff);
        for(int i=0;i<60;i++)c.drawCircle((i*423+11)%997,(i*i*23+45)%310,i%3+1,brush);
        star(c,89,116,12);star(c,207,201,7);star(c,347,78,10);star(c,645,148,10);
        star(c,865,80,14);star(c,739,215,6);star(c,955,185,9);
        hill(c,0xffa386d6,240,130,130,170,314,330,284,540,254,664,378,790,260,915,137,947,213,1000,182);
        hill(c,0xff8069bc,225,130,245,191,374,430,317,717,249,768,370,1000,222);
        hill(c,0xff554b9a,295,120,275,195,334,290,342,630,379,689,322,791,326,860,331,910,285,1000,280);
        hill(c,0xff39376f,337,172,321,252,397,513,378,796,363,872,389,1000,305);
        c.restore();
        brush.setColor(0x18ffffff);c.drawCircle(w/2,h*.48f,h*.46f,brush);
        brush.setColor(0x22ffffff);c.drawCircle(w/2,h*.48f,h*.375f,brush);
        brush.setColor(0x50231d58);c.drawOval(w/2-h*.185f,h*.85f,w/2+h*.185f,h*.9f,brush);
    }
}
