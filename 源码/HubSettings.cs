using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using static ModelDock.Ui;
namespace ModelDock;

internal static class HubSettings {
 const string Target="HuggingFace.ReadOnly.Download";
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
 struct Credential {
  public uint Flags,Type;
  public string TargetName;
  public IntPtr Comment;
  public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
  public uint BlobSize;
  public IntPtr Blob;
  public uint Persist,AttributeCount;
  public IntPtr Attributes,TargetAlias;
  public string UserName;
 }
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
 static extern bool CredWriteW(ref Credential value,uint flags);
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
 static extern bool CredEnumerateW(string filter,uint flags,out uint count,out IntPtr entries);
 [DllImport("advapi32.dll")]static extern void CredFree(IntPtr value);
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
 static extern bool CredReadW(string name,uint type,uint flags,out IntPtr entry);
 [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
 static extern bool CredDeleteW(string name,uint type,uint flags);
 internal static void RemoveVoice(Uri server){
  if(!CredDeleteW(VoiceOptions.Vault(server),1,0)&&Marshal.GetLastWin32Error()!=1168)throw new Win32Exception(Marshal.GetLastWin32Error());
 }
 internal static string ReadVoice(Uri server){
  if(!CredReadW(VoiceOptions.Vault(server),1,0,out var entry))throw new InvalidOperationException("没有此转写地址的密钥，请在语音设置里保存。");
  try{
   var value=Marshal.PtrToStructure<Credential>(entry);
   return Marshal.PtrToStringUTF8(value.Blob,(int)value.BlobSize)??throw new InvalidOperationException("无法读取转写密钥");
  }finally{CredFree(entry);}
 }
 // Only inspect the type and target fields. Token reads belong to the downloader.
 public static bool? Exists(string target=Target){
  if(!CredEnumerateW(target+"*",0,out var count,out var entries))return Marshal.GetLastWin32Error()==1168?false:null;
  try{
   for(int i=0;i<count;i++){
    var p=Marshal.ReadIntPtr(entries,i*IntPtr.Size);
    if(Marshal.ReadInt32(p,4)==1&&string.Equals(Marshal.PtrToStringUni(Marshal.ReadIntPtr(p,8)),target,StringComparison.OrdinalIgnoreCase))return true;
   }
   return false;
  }finally{CredFree(entries);}
 }
 public static void Save(SecureString key,string target=Target){
  if(key.Length<1||key.Length>512)throw new ArgumentException("请检查令牌长度");
  var plain=Marshal.SecureStringToGlobalAllocUnicode(key);
  var chars=new char[key.Length];byte[]? bytes=null;
  GCHandle pinned=default;
  try{
   Marshal.Copy(plain,chars,0,chars.Length);
   foreach(var ch in chars)if(ch<33||ch>126)throw new ArgumentException("令牌里有空格或非法字符");
   if(target==Target&&!chars.AsSpan().StartsWith("hf_"))throw new ArgumentException("Hugging Face 令牌应以 hf_ 开头");
   bytes=Encoding.UTF8.GetBytes(chars);pinned=GCHandle.Alloc(bytes,GCHandleType.Pinned);
   var value=new Credential{Type=1,TargetName=target,UserName=target==Target?"Hugging Face":"ModelDock Voice",BlobSize=(uint)bytes.Length,Blob=pinned.AddrOfPinnedObject(),Persist=2};
   if(!CredWriteW(ref value,0))throw new Win32Exception(Marshal.GetLastWin32Error());
  }finally{
   if(bytes!=null)CryptographicOperations.ZeroMemory(bytes);
   if(pinned.IsAllocated)pinned.Free();
   Array.Clear(chars);Marshal.ZeroFreeGlobalAllocUnicode(plain);
  }
 }
}
public partial class Shell {
 void Credentials(Panel parent){
  bool? state=HubSettings.Exists();
  var status=Badge(state==true?"已保存":state==false?"未配置":"未能读取",state==true?Accent:Muted,state==true?"#E6F5EF":"#F0F3F4");
  var form=new StackPanel{Visibility=Visibility.Collapsed};
  var key=new PasswordBox{Height=34,MaxLength=512,VerticalContentAlignment=VerticalAlignment.Center,Padding=new(10,2,10,2),BorderBrush=Line,PasswordChar='●'};
  var edit=B(state==false?"设置密钥":"更换密钥",()=>{
   form.Visibility=Visibility.Visible;key.Focus();
  },"Soft");
  Item(parent,"Hugging Face","公开仓库可直接下载  ·  受限仓库需先获得访问权限",status,edit);
  form.At(parent);form.Margin=new(0,14,0,0);
  var row=Columns(135,-1,0,0).At(form);
  T("只读令牌   hf_…",13,Gray).At(row);key.At(row,1);
  B("取消",()=>{key.Clear();form.Visibility=Visibility.Collapsed;},"Link").At(row,2).Margin=new(8,0,8,0);
  B("保存密钥",()=>{
   if(HubSettings.Exists()!=false&&!Confirm("此凭据由当前 Windows 用户共享。更换后，其他使用此凭据的程序也会使用新令牌。确认更换？"))return;
   try{
    using var secret=key.SecurePassword;HubSettings.Save(secret);key.Clear();
    Notice("密钥已保存到 Windows 凭据管理器，下载时验证权限");Navigate(7);
   }catch(Exception ex){Notice(ex.Message);}
  },"Primary").At(row,3);
  form.Unloaded+=(_,_)=>key.Clear();
  Divider(parent);
  Item(parent,"Windows 凭据管理器","HuggingFace.ReadOnly.Download    ·    仅供受限下载使用",B("申请令牌  ↗",()=>Open("https://huggingface.co/settings/tokens"),"Link"));
 }
}
