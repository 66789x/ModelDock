using System;
using System.IO;
using System.Runtime.InteropServices;

namespace ModelDock;

// A single fixed PCM buffer. Reset returns ownership before any memory is released.
internal sealed class Microphone:IDisposable {
 const int Capacity=180*32000;
 [StructLayout(LayoutKind.Sequential,Pack=2)]struct WaveFormat{
  public ushort Format,Channels;public uint Samples,Average;public ushort Align,Bits,Extra;
 }
 [StructLayout(LayoutKind.Sequential)]struct Header{
  public IntPtr Data;public uint Length,Recorded;public UIntPtr User;public uint Flags,Loops;public IntPtr Next;public UIntPtr Reserved;
 }
 [StructLayout(LayoutKind.Explicit,Size=12)]struct Position{
  [FieldOffset(0)]public uint Type;[FieldOffset(4)]public uint Value;
 }
 const string Winmm="winmm.dll";
 [DllImport(Winmm)]static extern uint waveInOpen(out IntPtr dev,uint id,ref WaveFormat format,IntPtr callback,IntPtr state,uint flags);
 [DllImport(Winmm)]static extern uint waveInPrepareHeader(IntPtr dev,IntPtr header,int size);
 [DllImport(Winmm)]static extern uint waveInAddBuffer(IntPtr dev,IntPtr header,int size);
 [DllImport(Winmm)]static extern uint waveInStart(IntPtr dev);
 [DllImport(Winmm)]static extern uint waveInReset(IntPtr dev);
 [DllImport(Winmm)]static extern uint waveInUnprepareHeader(IntPtr dev,IntPtr header,int size);
 [DllImport(Winmm)]static extern uint waveInClose(IntPtr dev);
 [DllImport(Winmm)]static extern uint waveInGetPosition(IntPtr dev,ref Position position,int size);
 IntPtr dev,pcm,head;bool prepared;
 static readonly int Size=Marshal.SizeOf<Header>();
 static void Check(uint code){
  if(code!=0)throw new InvalidOperationException($"无法录音（{code}），请检查默认麦克风和 Windows 麦克风权限。");
 }
 public Microphone(){
  try{
   var fmt=new WaveFormat{Format=1,Channels=1,Samples=16000,Average=32000,Align=2,Bits=16};
   Check(waveInOpen(out dev,uint.MaxValue,ref fmt,IntPtr.Zero,IntPtr.Zero,0));
   pcm=Marshal.AllocHGlobal(Capacity);head=Marshal.AllocHGlobal(Size);
   Marshal.StructureToPtr(new Header{Data=pcm,Length=Capacity},head,false);
   Check(waveInPrepareHeader(dev,head,Size));prepared=true;
   Check(waveInAddBuffer(dev,head,Size));Check(waveInStart(dev));
  }catch{Dispose();throw;}
 }
 public double Level(){
  if(dev==IntPtr.Zero)return 0;
  Position p=new(){Type=4};
  if(waveInGetPosition(dev,ref p,12)!=0||p.Type!=4)return 0;
  int end=(int)Math.Min(p.Value,(uint)Capacity)&~1;int peak=0;
  for(int i=Math.Max(0,end-4096);i<end;i+=16)peak=Math.Max(peak,Math.Abs((int)Marshal.ReadInt16(pcm,i)));
  return Math.Min(1,Math.Sqrt(peak/24000d));
 }
 public byte[] Finish(){
  try{
   Check(waveInReset(dev));var bytes=checked((int)Marshal.PtrToStructure<Header>(head).Recorded);
   if(bytes<8000||bytes>Capacity)throw new InvalidOperationException("录音太短或没有收到声音，请重试。");
   byte[] raw=new byte[bytes];Marshal.Copy(pcm,raw,0,bytes);
   return Wave(raw);
  }finally{Dispose();}
 }
 internal static byte[] Wave(byte[] raw){
  using var s=new MemoryStream(44+raw.Length);using var w=new BinaryWriter(s);
  w.Write("RIFF"u8);w.Write(36+raw.Length);w.Write("WAVEfmt "u8);w.Write(16);
  w.Write((ushort)1);w.Write((ushort)1);w.Write(16000);w.Write(32000);w.Write((ushort)2);w.Write((ushort)16);
  w.Write("data"u8);w.Write(raw.Length);w.Write(raw);
  return s.ToArray();
 }
 public void Dispose(){
  if(dev!=IntPtr.Zero){
   waveInReset(dev);
   if(prepared&&waveInUnprepareHeader(dev,head,Size)!=0)return;
   waveInClose(dev);dev=IntPtr.Zero;prepared=false;
  }
  if(head!=IntPtr.Zero){Marshal.FreeHGlobal(head);head=IntPtr.Zero;}
  if(pcm!=IntPtr.Zero){Marshal.FreeHGlobal(pcm);pcm=IntPtr.Zero;}
 }
}
