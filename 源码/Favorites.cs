using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using static ModelDock.Ui;

namespace ModelDock;
public partial class Shell {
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
   var text=T("",13,Ink,star);
   if(star)text.Inlines.Add(new Run("★  "){FontFamily=new("Segoe UI Symbol"),Foreground=Paint("#E1A124")});
   text.Inlines.Add(new Run(label));
   var entry=new ComboBoxItem{Content=text,Tag=choice,HorizontalContentAlignment=HorizontalAlignment.Left};
   text.HorizontalAlignment=HorizontalAlignment.Left;
   System.Windows.Automation.AutomationProperties.SetName(entry,label);
   if(choice is string key&&settings.Profiles.TryGetValue(key,out var profile))
    entry.ToolTip=$"{profile.Model.Name}\n{profile.Engine}   ·   {profile.ContextK}K   ·   {profile.Parallel} 路";
   if(choice is ContextProfile preset)
    entry.ToolTip=$"固定每路上下文为 {preset.ContextK}K，保留当前模型、引擎和其他参数";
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
   SetPlan(draft with{ContextK=preset.ContextK,FollowCC=false},null);
   return;
  }
  settings.Selected=null;Persist();UpdateStar();
 }
 void UpdateStar(){
  bool saved=draft!=null&&settings.Selected!=null&&settings.Profiles.ContainsKey(settings.Selected);
  bool on=saved&&settings.Favorites.Contains(settings.Selected!);
  Star.IsEnabled=RenamePreset.IsEnabled=draft!=null;
  Star.Content=on?"★":"☆";Star.Foreground=on?Gold:Ochre;
  Star.ToolTip=on?"取消收藏，保留方案":saved?"收藏方案，置顶到列表":"直接收藏当前配置，可用左侧铅笔改名";
  System.Windows.Automation.AutomationProperties.SetName(Star,on?"取消收藏":"收藏当前方案");
  RenamePreset.ToolTip=saved?"重命名方案":"命名并保存当前配置";
  SaveAs.Content=saved?"另存为新方案":"保存方案";
 }
 static readonly System.Windows.Media.Brush Gold=Paint("#F2A918"),Ochre=Paint("#AB7525");
 string NewProfileName(RunPlan p){
  string basis=$"{BrandName(p.Engine.Kind)} · {p.Parallel} 路 · {p.ContextK}K";
  string name=basis;
  for(int n=2;settings.Profiles.ContainsKey(name);n++)name=$"{basis} ({n})";
  return name;
 }
 // Compare chat options too. Same() only checks whether an engine restart is needed.
 static bool SameProfile(RunPlan a,RunPlan b)=>
  a==b || (a.FollowCC&&b.FollowCC&&a with{ContextK=b.ContextK}==b);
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
  settings.Selected=key;
  RebindProfiles();
  Notice($"已收藏「{key}」");
 }
 void ToggleFavorite(string name){
  if(!settings.Profiles.ContainsKey(name))return;
  if(!settings.Favorites.Remove(name))settings.Favorites.Add(name);
  RebindProfiles();
  Notice(settings.Favorites.Contains(name)?"已收藏，方案已置顶":"已取消收藏，方案仍保留");
 }
 void RebindProfiles(){
  changing=true;BindProfiles(draft,settings.Selected);changing=false;
  UpdateStar();Persist();if(current==7)Navigate(7);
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
  RebindProfiles();
 }
}
