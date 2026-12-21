using System;
using System.Collections.Generic;
using System.Linq;

namespace LibrarySearch {
 /* 搜索筛选工具栏的类别布局：顺序 + 显示/隐藏。
    面板里有两处筛选条：结果列表上方的类型筛选（全部/原理图/PCB 封装），
    以及在线搜索的筛选行（分类/封装/品牌/有库存/排序）。
    两者共用这一份配置，各自只渲染自己负责的类别，
    因此顺序与隐藏状态在两处始终一致，不会出现「这里排第一、那里排最后」。
    需求见 writing-block.md 第三节第 2 条。 */
 public sealed class ToolbarLayout {
  // 类别键。三个类型键属于结果列表，其余属于在线搜索筛选行。
  public const string KindAll="kind-all",KindSymbol="kind-symbol",KindFootprint="kind-footprint";
  public const string Catalog="catalog",Package="package",Brand="brand",Stock="stock",Sort="sort";

  static readonly string[] DefaultOrder={KindAll,KindSymbol,KindFootprint,Catalog,Package,Brand,Stock,Sort};

  public string[] Order {get;set;}
  public string[] Hidden {get;set;}

  public ToolbarLayout(){Order=(string[])DefaultOrder.Clone();Hidden=new string[0];}

  public static bool IsKnown(string key){return key!=null&&DefaultOrder.Contains(key);}

  public static string Label(string key){
   switch(key){
    case KindAll:return "全部";
    case KindSymbol:return "原理图";
    case KindFootprint:return "PCB 封装";
    case Catalog:return "分类";
    case Package:return "封装";
    case Brand:return "品牌";
    case Stock:return "有库存";
    case Sort:return "相关性排序";
   }
   return key??"";
  }

  public static string Hint(string key){
   switch(key){
    case KindAll:return "结果列表：显示全部类型";
    case KindSymbol:return "结果列表：只显示原理图符号";
    case KindFootprint:return "结果列表：只显示 PCB 封装";
    case Catalog:return "在线搜索：按器件分类筛选";
    case Package:return "在线搜索：按封装筛选";
    case Brand:return "在线搜索：按品牌筛选";
    case Stock:return "在线搜索：只显示有库存的元件";
    case Sort:return "在线搜索：当前页结果的排序方式";
   }
   return "";
  }

  /* 校验并补全：丢弃未知键与重复项，补回缺失的默认类别。
     以后新增自定义筛选类别时，旧配置不会把新类别弄丢。 */
  public static ToolbarLayout Effective(ToolbarLayout source){
   var layout=new ToolbarLayout();
   if(source==null)return layout;
   var order=new List<string>();
   if(source.Order!=null)foreach(string key in source.Order)if(IsKnown(key)&&!order.Contains(key))order.Add(key);
   foreach(string key in DefaultOrder)if(!order.Contains(key))order.Add(key);
   layout.Order=order.ToArray();
   var hidden=new List<string>();
   if(source.Hidden!=null)foreach(string key in source.Hidden)if(IsKnown(key)&&!hidden.Contains(key))hidden.Add(key);
   layout.Hidden=hidden.ToArray();
   return layout;
  }

  public bool IsVisible(string key){return key!=null&&!Hidden.Contains(key);}

  public static string[] AllKeys(){return (string[])DefaultOrder.Clone();}

  /* 右键「选择」菜单勾选切换：返回新布局，不改原对象。 */
  public ToolbarLayout WithVisibility(string key,bool visible){
   var layout=Effective(this);
   var hidden=layout.Hidden.ToList();
   if(visible)hidden.Remove(key);
   else if(IsKnown(key)&&!hidden.Contains(key))hidden.Add(key);
   layout.Hidden=hidden.ToArray();
   return Effective(layout);
  }

  public ToolbarLayout ToggleVisibility(string key){return WithVisibility(key,!IsVisible(key));}

  /* 按配置顺序返回可见类别；给出 group 时只返回该组内的类别。 */
  public string[] VisibleKeys(params string[] group){
   var result=new List<string>();
   foreach(string key in Order){
    if(!IsVisible(key))continue;
    if(group!=null&&group.Length>0&&!group.Contains(key))continue;
    result.Add(key);
   }
   return result.ToArray();
  }

  public ToolbarLayout Copy(){return new ToolbarLayout{Order=(string[])Order.Clone(),Hidden=(string[])Hidden.Clone()};}

  public bool IsDefault(){
   if(Hidden.Length>0)return false;
   if(Order.Length!=DefaultOrder.Length)return false;
   for(int i=0;i<Order.Length;i++)if(Order[i]!=DefaultOrder[i])return false;
   return true;
  }

  public string Describe(){
   int total=Order.Length,shown=total-Hidden.Length;
   return IsDefault()?"默认布局（显示全部 "+total+" 个类别）":"已显示 "+shown+" / "+total+" 个类别";
  }
 }
}
