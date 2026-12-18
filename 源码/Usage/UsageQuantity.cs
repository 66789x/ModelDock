using System.Globalization;

namespace ModelDock;

internal enum TokenUnit { Auto, Tokens, Millions }

// Unit selection affects labels only. Totals, graph heights and exports use original counts.
internal readonly record struct UsageQuantity(long? Tokens,TokenUnit Mode,bool Limited=false) {
 const long Million=1_000_000;
 static readonly CultureInfo Format=CultureInfo.InvariantCulture;
 bool InMillions=>Mode==TokenUnit.Millions||Mode==TokenUnit.Auto&&Tokens>=Million;
 string Prefix=>Limited?"≥ ":"";
 public string Unit=>Tokens==null?"":InMillions?"M":"tokens";
 public string Number {
  get{
   if(Tokens is not long n)return "—";
   if(!InMillions)return Prefix+n.ToString("N0",Format);
   // A small real count must never round to zero. A lower bound must never round up.
   if(n<Million)return Prefix+((decimal)n/Million).ToString("0.00####",Format);
   decimal value=Limited?(n/10_000)/100m:(decimal)n/Million;
   return Prefix+value.ToString("N2",Format);
  }
 }
 public string Compact=>Unit=="M"?Number+" M":Number;
 public string Exact=>Tokens is long n?Prefix+n.ToString("N0",Format)+" tokens":"—";
 public string Detail=>Unit=="M"?Compact+"（"+Exact+"）":Exact;
}
