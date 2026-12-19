using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static ModelDock.Ui;

namespace ModelDock;
public partial class Shell {
 // A modified draft can still target the original without claiming that it is saved.
 string? modifiedProfile;
 RunPlan? editSnapshot;
 string? ProfileTarget=>draft!=null&&(settings.Selected??modifiedProfile) is string key&&settings.Profiles.ContainsKey(key)?key:null;
 sealed record DeletedProfile(string Name,RunPlan Saved,bool Pinned,RunPlan? Draft);
 DeletedProfile? deletedProfile;
 // A built-in changes only the context. Saved profiles retain their own keys, even for identical labels.
 sealed record ContextProfile(string Label,int ContextK);
 static readonly ContextProfile[] ContextProfiles=[new("默认方案 · 128K",128),new("常用方案 · 256K",256)];
 static ContextProfile? FixedProfile(RunPlan? p)=>p is {FollowCC:false}
  ? ContextProfiles.FirstOrDefault(item=>item.ContextK==p.ContextK) : null;
 static string ProfileLabel(RunPlan? p)=>FixedProfile(p)?.Label??"自定义";
 int initialContext=128;
 void BindProfiles(RunPlan? p,string? title){
  var entries=new List<ComboBoxItem>();
  void Add(string label,object? choice=null,bool star=false){
   var entry=new ComboBoxItem{Content=label,Tag=choice,HorizontalContentAlignment=HorizontalAlignment.Left};
   if(star)entry.ContentTemplate=(DataTemplate)FindResource("FavoriteProfileLabel");
   System.Windows.Automation.AutomationProperties.SetName(entry,label);
   if(choice is string key&&settings.Profiles.TryGetValue(key,out var profile))
    entry.ToolTip=$"{profile.Model.Name}\n{profile.Engine}   ·   {profile.ContextK}K   ·   {profile.Parallel} 路";
   if(choice is ContextProfile preset)
    entry.ToolTip=$"固定每路上下文为 {preset.ContextK}K。自动输出上限 {preset.ContextK/4}K，保留手动上限。";
   entries.Add(entry);
  }
  foreach(var key in settings.Profiles.Keys.Where(settings.Favorites.Contains))
   Add(ContextProfiles.Any(x=>x.Label==key)||key=="自定义配置"?"我的方案   /   "+key:key,key,true);
  foreach(var preset in ContextProfiles)Add(preset.Label,preset);
  if(p!=null)Add("自定义配置");
  foreach(var (key,plan) in settings.Profiles)
   if(p!=null&&!settings.Favorites.Contains(key)&&plan.Model.Path.Equals(p.Model.Path,StringComparison.OrdinalIgnoreCase))Add("我的方案   /   "+key,key);
  Profiles.ItemsSource=entries;
  if(p==null)Profiles.SelectedItem=entries.First(item=>item.Tag is ContextProfile preset&&preset.ContextK==initialContext);
  else SelectProfile(p,title);
 }
 void SelectProfile(RunPlan p,string? title){
  var items=Profiles.Items.Cast<ComboBoxItem>();
  var saved=title==null?null:items.FirstOrDefault(item=>item.Tag is string key&&key==title);
  var preset=FixedProfile(p);
  Profiles.SelectedItem=saved??items.FirstOrDefault(item=>Equals(item.Tag,preset));
 }
 void ChooseProfile(int i){
  if(i<0||i>=Profiles.Items.Count||Profiles.Items[i] is not ComboBoxItem item)return;
  if(item.Tag is string key){UseProfile(key);return;}
  if(item.Tag is ContextProfile preset){
   if(draft==null){initialContext=preset.ContextK;return;}
   SetPlan(TokenBudget.Fixed(draft,preset.ContextK),null);
   return;
  }
  settings.Selected=null;modifiedProfile=null;editSnapshot=null;Persist();UpdateStar();
 }
 void UpdateStar(){
  var key=ProfileTarget;
  bool personal=key!=null,editing=personal&&editSnapshot!=null;
  bool saved=personal&&modifiedProfile==null;
  bool on=saved&&settings.Favorites.Contains(settings.Selected!);
  Star.IsEnabled=RenamePreset.IsEnabled=draft!=null;
  Star.Content=on?"★":"☆";Star.Foreground=on?Gold:Ochre;
  Star.ToolTip=on?"取消收藏，保留方案":saved?"收藏方案，置顶到列表":personal?"按当前参数另存并收藏":"直接收藏当前配置";
  System.Windows.Automation.AutomationProperties.SetName(Star,on?"取消收藏":"收藏当前方案");
  ProfileActionIcon.Text=personal?"\uE70F":"\uE710";
  ProfileActionLabel.Text=personal?"修改":"添加";
  RenamePreset.ToolTip=personal?$"修改「{key}」的名称和运行参数":"将当前配置添加为个人方案";
  System.Windows.Automation.AutomationProperties.SetName(RenamePreset,personal?"修改当前方案":"添加方案");
  DeletePreset.Visibility=personal?Visibility.Visible:Visibility.Collapsed;
  DeletePreset.ToolTip=$"删除「{key}」，保留模型文件和当前运行配置";
  Profiles.Visibility=ProfileActions.Visibility=SaveProfileActions.Visibility=editing?Visibility.Collapsed:Visibility.Visible;
  ProfileNameBox.Visibility=EditProfileActions.Visibility=editing?Visibility.Visible:Visibility.Collapsed;
  UpdatePreset.Visibility=modifiedProfile!=null&&personal?Visibility.Visible:Visibility.Collapsed;
  UpdatePreset.ToolTip=$"将当前参数保存到「{key}」";
  SaveAs.Content=personal?"另存为":"保存方案";
 }
 void BeginProfileEdit(){
  if(ProfileTarget is not string name){SaveDraft();return;}
  editSnapshot=draft;
  ProfileNameBox.Text=name;UpdateStar();
  ProfileNameBox.Focus();ProfileNameBox.SelectAll();
 }
 void CancelProfileChanges(){
  if(editSnapshot is not RunPlan original)return;
  editSnapshot=null;
  if(draft!=original){
   var model=models.FirstOrDefault(m=>m.Path.Equals(original.Model.Path,StringComparison.OrdinalIgnoreCase));
   var engine=engines.FirstOrDefault(e=>e.Path.Equals(original.Engine.Path,StringComparison.OrdinalIgnoreCase));
   if(model==null||engine==null){
    modifiedProfile=null;settings.Selected=null;RebindProfiles();
    Notice("原模型或引擎已移出，保留当前参数，已保存的方案未改动");return;
   }
   changing=true;Models.SelectedItem=model;Models.ToolTip=model.Path;BindEngines(model,engine);changing=false;
   SetPlan(original with{Model=model,Engine=engine},ProfileTarget,editing:true);
  }
  else UpdateStar();
  Profiles.Focus();
 }
 // Publish changes to the UI only after the portable settings file has been saved.
 bool CommitProfiles(Settings next){
  try{
   if(!Store.Save(next)){Notice("设置处于只读状态，方案未更改");return false;}
  }catch(Exception e){Log(e.Message);Notice("无法保存方案，请检查目录权限");return false;}
  saveTimer.Stop();
  settings.Profiles=next.Profiles;settings.Favorites=next.Favorites;settings.Selected=next.Selected;
  return true;
 }
 Settings CopyProfiles()=>settings with{Profiles=new(settings.Profiles),Favorites=new(settings.Favorites)};
 void SaveProfileChanges(){
  if(draft==null||ProfileTarget is not string key)return;
  var name=editSnapshot!=null?ProfileNameBox.Text.Trim():key;
  if(name.Length==0){Notice("请输入方案名称");ProfileNameBox.Focus();return;}
  if(name!=key&&settings.Profiles.ContainsKey(name)){Notice("已有同名方案，请换一个名称");ProfileNameBox.Focus();return;}
  var next=CopyProfiles();
  if(name!=key){
   next.Profiles.Remove(key);
   if(next.Favorites.Remove(key))next.Favorites.Add(name);
  }
  next.Profiles[name]=draft;next.Selected=name;
  if(!CommitProfiles(next))return;
  editSnapshot=null;modifiedProfile=null;
  RebindProfiles(false);Notice($"已保存「{name}」");Profiles.Focus();
 }
 void RemoveProfile(string name,bool offerUndo){
  if(!settings.Profiles.TryGetValue(name,out var saved))return;
  bool selected=ProfileTarget==name;
  var next=CopyProfiles();
  next.Profiles.Remove(name);
  var removed=new DeletedProfile(name,saved,next.Favorites.Remove(name),selected?draft:null);
  if(selected)next.Selected=null;
  if(!CommitProfiles(next))return;
  if(selected){modifiedProfile=null;editSnapshot=null;}
  RebindProfiles(false);
  if(!offerUndo)return;
  Notice($"已删除方案「{name}」");
  deletedProfile=removed;Toast.IsHitTestVisible=true;UndoDelete.Visibility=Visibility.Visible;
  toastTimer.Interval=TimeSpan.FromSeconds(8);
 }
 void RestoreDeletedProfile(){
  if(deletedProfile is not {} removed)return;
  var next=CopyProfiles();
  if(!next.Profiles.TryAdd(removed.Name,removed.Saved)){Notice("已有同名方案，未覆盖");return;}
  if(removed.Pinned)next.Favorites.Add(removed.Name);
  bool restore=ProfileTarget==null&&removed.Draft!=null&&ReferenceEquals(draft,removed.Draft);
  if(restore&&SameProfile(removed.Saved,removed.Draft!))next.Selected=removed.Name;
  if(!CommitProfiles(next))return;
  if(restore&&next.Selected==null)modifiedProfile=removed.Name;
  RebindProfiles(false);Notice($"已恢复「{removed.Name}」");
 }
 static readonly System.Windows.Media.Brush Gold=Paint("#F2A918"),Ochre=Paint("#AB7525");
 string NewProfileName(RunPlan p){
  string basis=$"{BrandName(p.Engine.Kind)} · {p.Parallel} 路 · {p.ContextK}K";
  string name=basis;
  for(int n=2;settings.Profiles.ContainsKey(name);n++)name=$"{basis} ({n})";
  return name;
 }
 // Compare chat options too. Same() only checks whether an engine restart is needed.
 static bool SameProfile(RunPlan a,RunPlan b){
  // Updated metadata and a newly resolved CC window do not edit a saved profile.
  if(a.Model.Path==b.Model.Path)a=a with{Model=b.Model};
  return a==b || (a.FollowCC&&b.FollowCC&&a with{ContextK=b.ContextK,MaxTokens=b.MaxTokens}==b);
 }
 void StarCurrent(){
  if(draft==null)return;
  if(settings.Selected is string name&&settings.Profiles.ContainsKey(name)){
   ToggleFavorite(name);return;
  }
  var key=settings.Profiles.Where(pair=>SameProfile(pair.Value,draft))
   .OrderByDescending(pair=>settings.Favorites.Contains(pair.Key)).Select(pair=>pair.Key).FirstOrDefault();
  if(key==null){
   key=NewProfileName(draft);
   settings.Profiles.Add(key,draft);
  }
  settings.Favorites.Add(key);
  settings.Selected=key;modifiedProfile=null;editSnapshot=null;
  RebindProfiles();
  Notice($"已收藏「{key}」");
 }
 void ToggleFavorite(string name){
  if(!settings.Profiles.ContainsKey(name))return;
  if(!settings.Favorites.Remove(name))settings.Favorites.Add(name);
  RebindProfiles();
  Notice(settings.Favorites.Contains(name)?"已收藏，方案已置顶":"已取消收藏，方案仍保留");
 }
 void RebindProfiles(bool persist=true){
  changing=true;BindProfiles(draft,ProfileTarget);changing=false;
  UpdateStar();if(persist)Persist();if(current==7)Navigate(7);
 }
 void RenameProfile(string name){
  if(!settings.Profiles.TryGetValue(name,out var plan))return;
  var field=new TextBox{Text=name,MaxLength=60};
  if(!Ask("重命名方案",[("新名称",field)],"保存",()=>!string.IsNullOrWhiteSpace(field.Text)))return;
  var next=field.Text.Trim();if(next==name)return;
  if(settings.Profiles.ContainsKey(next)){Notice("已有同名方案，请换一个名称");return;}
  settings.Profiles.Remove(name);settings.Profiles[next]=plan;
  if(settings.Favorites.Remove(name))settings.Favorites.Add(next);
  if(settings.Selected==name)settings.Selected=next;
  if(modifiedProfile==name)modifiedProfile=next;
  if(editSnapshot!=null&&ProfileTarget==next)ProfileNameBox.Text=next;
  RebindProfiles();
 }
}
