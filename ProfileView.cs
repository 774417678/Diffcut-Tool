using System;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;

public partial class Library {
    readonly PresetBar profileBar=new PresetBar{Name="CompressionBar"};
    void BindProfiles(){
        var b=storage.profiles;if(b==null)return;
        profileBar.Bind(b.entries.Select(p=>p.name).ToArray(),b.entries.IndexOf(b.Current),ink.Night);
        profileBar.Describe(b.entries.Select(p=>p.description).ToArray());
        tip.SetToolTip(profileBar,b.Current.name+" · "+b.Current.description+"\n方向键切换，Ctrl+S 另存。可在设置 → 预设中编辑。");
    }
    void SyncProfileControls(){
        unityDiff.Checked=storage.unityDiff;codec.SetLosslessOnly(storage.unityDiff);codec.SelectedIndex=storage.unity;
        share.Checked=storage.share;rpg.SelectedIndex=Array.IndexOf(Presets.Levels,storage.level);
        jobs.Invalidate();ShowSelection();BindProfiles();
    }
    StoragePaths VisibleSettings(){
        var s=storage.Draft();s.level=Presets.Levels[rpg.SelectedIndex];s.unity=codec.SelectedIndex;
        s.share=share.Checked;s.unityDiff=unityDiff.Checked;return s;
    }
    void CommitSelection(StoragePaths s,string id){
        s.profiles.Select(id,s);s.Save();storage=s;SyncProfileControls();
        Append("压缩预设："+s.profiles.Current.name+(busy?"（下批生效）":""));
    }
    void SwitchProfile(int i){
        try{var s=VisibleSettings();var b=s.profiles;if(b.active=="none")b.Current.Capture(s);CommitSelection(s,b.entries[i].id);}
        catch(Exception ex){BindProfiles();Error(ex.Message);}
    }
    void SaveProfile(){
        try{var s=VisibleSettings();var b=s.profiles;var p=ProfileNameDialog.Create(this,ink,b,s,null);
            if(p!=null){if(b.active=="none")b.Current.Capture(s);CommitSelection(s,p.id);}}
        catch(Exception ex){Error(ex.Message);}
    }
}

internal static class ProfileNameDialog {
    internal static CompressionProfile Create(Form owner,Ink ink,CompressionProfiles book,StoragePaths source,CompressionProfile existing){
        int n=1;while(book.entries.Any(e=>e.name=="预设 "+n))n++;
        bool fixedName=existing!=null && (existing==book.lan || CompressionProfiles.Keys.Contains(existing.id));
        using(var d=new Form{Text=existing==null?"保存为预设":"名称与介绍",Font=owner.Font,ClientSize=new Size(412,224),AutoScaleMode=AutoScaleMode.None,FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false,StartPosition=FormStartPosition.CenterParent}){
            var name=new TextBox{Name="ProfileName",MaxLength=24,ReadOnly=fixedName,Text=existing==null?"预设 "+n:existing.name,Tag="input"};
            var caption=new TextBox{Name="ProfileDescription",MaxLength=48,Text=existing==null?"自定义压缩参数":existing.description,Tag="input"};
            name.SetBounds(24,46,364,28);caption.SetBounds(24,112,364,28);
            var save=new TileButton("保存","primary",null,delegate{
                string text=name.Text.Trim();if(text.Length==0 || book.entries.Concat(new[]{book.lan}).Any(e=>e!=existing && String.Equals(e.name,text,StringComparison.OrdinalIgnoreCase))){MessageBox.Show(d,"请输入不重复的预设名称。");return;}
                d.DialogResult=DialogResult.OK;});
            var cancel=new TileButton("取消","normal",null,()=>d.DialogResult=DialogResult.Cancel);
            save.SetBounds(285,164,103,38);cancel.SetBounds(171,164,103,38);
            d.Controls.AddRange(new Control[]{new Label{Text="预设名称",Left=23,Top=18,Width=320},name,new Label{Text="小字介绍（建议 12 字以内）",Left=23,Top=85,Width=320},caption,save,cancel});
            d.AcceptButton=save;d.CancelButton=cancel;d.Shown+=(a,e)=>{ink.Apply(d);(fixedName?caption:name).SelectAll();};ink.Apply(d);
            if(d.ShowDialog(owner)!=DialogResult.OK)return null;
            string info=caption.Text.Trim();if(info.Length==0)info="自定义压缩参数";
            if(existing==null)return book.Add(name.Text.Trim(),info,source);
            existing.name=name.Text.Trim();existing.description=info;return existing;
        }
    }
}

internal sealed partial class SettingsDialog {
    readonly CompressionProfile editingProfile;
    CompressionProfiles profiles;
    readonly List<Control> profileControls=new List<Control>();
    readonly ListBox profileList=new ListBox{Name="ProfileList",BorderStyle=BorderStyle.None,IntegralHeight=false,DrawMode=DrawMode.OwnerDrawFixed,ItemHeight=35};
    TileButton useProfile,deleteProfile,restoreProfile;
    CompressionProfile SelectedProfile {get{return profileList.SelectedItem as CompressionProfile;}}
    void BuildProfiles(StoragePaths input){
        profiles=CompressionProfiles.Open(input);
        profileList.SetBounds(207,92,151,315);Controls.Add(profileList);profileControls.Add(profileList);
        profileList.SelectedIndexChanged+=(a,e)=>UpdateProfileButtons();
        profileList.DoubleClick+=(a,e)=>EditProfile();
        profileList.DrawItem+=(a,e)=>{
            if(ink==null || e.Index<0 || e.Index>=profileList.Items.Count)return;
            var p=(CompressionProfile)profileList.Items[e.Index];bool selected=(e.State&DrawItemState.Selected)!=0;
            var r=e.Bounds;using(var brush=new SolidBrush(ink.Paper))e.Graphics.FillRectangle(brush,r);
            if(selected)Ink.Fill(e.Graphics,ink.Tint,new Rectangle(0,r.Top+1,r.Width-2,33),9);
            TextRenderer.DrawText(e.Graphics,(profiles.active==p.id?"✓  ":"    ")+p.name,Font,new Rectangle(5,r.Top,r.Width-8,35),selected?ink.Violet:ink.Text,TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
        };
        Func<string,string,int,int,int,Action,TileButton> add=(text,style,x,y,width,action)=>{
            var b=ButtonAt(text,style,x,y,width,action);b.OnPaper=true;profileControls.Add(b);return b;};
        add("＋ 新建预设","active",207,416,151,delegate{
            var p=ProfileNameDialog.Create(this,ink,profiles,ReadControls(),null);if(p!=null)RefreshProfiles(p);});
        useProfile=add("应用预设","primary",575,39,112,UseProfile);
        add("编辑参数","active",379,366,148,EditProfile);
        add("名称与介绍","normal",537,366,150,delegate{if(SelectedProfile!=null){var p=SelectedProfile;ProfileNameDialog.Create(this,ink,profiles,null,p);RefreshProfiles(p);}});
        restoreProfile=add("恢复默认","quiet",379,416,148,ResetProfile);
        deleteProfile=add("删除预设","quiet",537,416,150,DeleteProfile);
        foreach(var c in profileControls)c.Visible=false;
    }
    void ThemeProfiles(){if(profiles!=null){profileList.BackColor=ink.Paper;profileList.Invalidate();}}
    void SetupProfileEditor(CompressionProfile p){
        Text="编辑预设 · "+p.name;((Button)AcceptButton).Text="完成编辑";
        foreach(var t in tabs)t.Visible=false;compression.Visible=checkUpdate.Visible=release.Visible=false;
        int y=55;foreach(int n in (p.id=="lan"?new[]{1,8,9}:children)){
            tabs[n].SetBounds(22,y,142,34);tabs[n].Visible=true;y+=36;
        }
        workers.Enabled=threads.Enabled=godotWorkers.Enabled=kiriWorkers.Enabled=false;
        if(p.id=="lan"){shared.Checked=false;shared.Enabled=false;shared.Text="手机独立副本，不共享 NW.js";}
        SelectPage(1);
    }
    void CaptureActive(StoragePaths s){
        if(!profiles.Current.Matches(s)){
            if(profiles.active!="none")profiles.active="none";
            profiles.Current.Capture(s);
        }
    }
    void LoadProfile(CompressionProfile p){var s=ReadControls();p.Apply(s);foreach(int n in children)LoadPage(s,n);}
    void RefreshProfiles(CompressionProfile selected){
        profileList.BeginUpdate();try{profileList.Items.Clear();foreach(var p in profiles.entries)profileList.Items.Add(p);profileList.Items.Add(profiles.lan);profileList.SelectedItem=selected;}finally{profileList.EndUpdate();}
        UpdateProfileButtons();
    }
    void UpdateProfileButtons(){var p=SelectedProfile;if(p==null)return;
        bool network=p==profiles.lan,active=profiles.Current==p;
        useProfile.Text=network?"独立生效":active?"当前预设":"应用预设";useProfile.Enabled=!network && !active;
        deleteProfile.Enabled=!network && !CompressionProfiles.Keys.Contains(p.id);restoreProfile.Enabled=!deleteProfile.Enabled;Invalidate();}
    void UseProfile(){var p=SelectedProfile;if(p==null || p==profiles.lan)return;profiles.active=p.id;LoadProfile(p);RefreshProfiles(p);}
    void EditProfile(){var p=SelectedProfile;if(p==null)return;var s=ReadControls();p.Apply(s);
        using(var d=new SettingsDialog(s,true,false,p)){
            if(d.ShowDialog(this)!=DialogResult.OK)return;
            if(p==profiles.lan){
                var phone=new CompressionProfile();phone.Capture(d.Result);
                foreach(string key in new[]{"rpgDiffcut","level","deltaMode","imageFormat","imageReencode","webpMethod","webpQuality","audioEnabled","audioCodec","audioQuality","opusRate","videoEnabled","videoCodec","av1Preset","av1Crf","hevcPreset","hevcCrf"})p.values[key]=phone.values[key];
            }else p.Capture(d.Result);
            if(profiles.Current==p)LoadProfile(p);RefreshProfiles(p);
        }
    }
    void ResetProfile(){var p=SelectedProfile;if(p==null || (p!=profiles.lan && !CompressionProfiles.Keys.Contains(p.id)))return;
        if(MessageBox.Show(this,"恢复「"+p.name+"」的默认参数和介绍？",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        var original=CompressionProfiles.Default(p.id,new StoragePaths());p.values=original.values;p.description=original.description;
        if(p==profiles.Current)LoadProfile(p);RefreshProfiles(p);
    }
    void DeleteProfile(){var p=SelectedProfile;if(p==null || p==profiles.lan || CompressionProfiles.Keys.Contains(p.id))return;
        if(MessageBox.Show(this,"删除「"+p.name+"」？",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
        if(profiles.Current==p){profiles.active="none";LoadProfile(profiles.Current);}profiles.entries.Remove(p);RefreshProfiles(profiles.Current);
    }
    void PaintProfiles(Graphics g){
        var p=SelectedProfile;if(p==null)return;var s=p.Read();bool lan=p==profiles.lan;
        Action<string,int,Color> line=(text,y,c)=>TextRenderer.DrawText(g,text,small,new Rectangle(377,y,313,26),c,TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
        line(p.name,88,ink.Violet);line(p.description,115,ink.Text);
        line("RPG  ·  "+(s.rpgDiffcut?"差分":"独立")+"  /  "+s.imageFormat+(s.imageFormat.EndsWith("lossy")?" Q"+s.webpQuality:""),156,ink.Text);
        line("音频  ·  "+(s.audioEnabled?s.AudioLabel:"保留原声"),184,ink.Text);
        line("视频  ·  "+(s.videoEnabled?s.VideoLabel:"保留原片"),212,ink.Text);
        if(lan){line("仅对新接收的 MV / MZ 任务生效",256,ink.Violet);line("手机使用独立副本，不共享 NW.js",284,ink.Muted);line("恢复默认时使用原始 medium 参数",312,ink.Muted);}
        else{
            line("Unity  ·  "+Presets.Unity[s.unity]+(s.unityDiff?"  /  图片差分":""),242,ink.Text);
            string image=s.godotLossy?(s.godotWebpEnabled?"分流 Q":"有损 Q")+s.godotLossyQuality:s.godotWebpEnabled?"无损 WebP":"保留原图";
            line("Godot  ·  "+image+"  /  "+(s.godotAudioEnabled?"Opus "+(s.godotCustomRate?s.godotOpusRate:32)+"k":"原声")+"  /  "+(s.godotVideo=="keep"?"原片":s.godotVideo),270,ink.Text);
            line("Kirikiri  ·  "+(s.kiriHigh?"LZ4 HC "+s.kiriLevel:"LZ4")+(s.kiriVideoEnabled?"  /  视频压缩":""),298,ink.Text);
            line("磁盘  ·  "+(s.lzx?"静态 LZX":"NTFS "+s.ntfs),326,ink.Text);
        }
    }
}
