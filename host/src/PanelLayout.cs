using System;

namespace LibrarySearch {
 /* 主体面板尺寸（writing-block.md 第六节）：
    左右主体宽度比例、底部预览高度比例、底部预览是否完全折叠。
    三者都要记住；Effective() 负责把越界或缺失的值拉回可用范围。 */
 public sealed class PanelLayout {
  // 右侧详情占主体宽度的百分比（左侧结果列表占其余部分）。
  public float DetailWidth=42F;
  // 底部预览占主体高度的百分比（上方结果/详情占其余部分）。
  public float PreviewHeight=40F;
  // 底部预览完全折叠：只留一条可展开的拖动条。
  public bool PreviewCollapsed;
  // 详情内部：图头占详情弹性高度（图头+页签内容）的百分比。
  public float DetailHeaderHeight=42F;
  // 详情内部：产品图占图头弹性宽度（图+信息列）的百分比。
  public float DetailImageWidth=54F;
  // 详情内部：资源表占详情弹性高度（图头+页签内容+资源表）的百分比。
  // local.13 新增；旧 settings 无此字段时反序列化为 0，按缺失回落默认。
  public float DetailResourceHeight=18F;
  // 预览两格：原理图占弹性宽度的百分比（中间分隔条，local.13 恢复）。
  public float PreviewSplitWidth=50F;

  public const float MinDetailWidth=20F,MaxDetailWidth=80F,MinPreviewHeight=15F,MaxPreviewHeight=75F;
  public const float MinDetailHeaderHeight=25F,MaxDetailHeaderHeight=70F,MinDetailImageWidth=30F,MaxDetailImageWidth=75F;
  public const float MinDetailResourceHeight=10F,MaxDetailResourceHeight=40F,MinPreviewSplitWidth=25F,MaxPreviewSplitWidth=75F;
  public const float DefaultDetailWidth=42F,DefaultPreviewHeight=40F,DefaultDetailHeaderHeight=42F,DefaultDetailImageWidth=54F;
  public const float DefaultDetailResourceHeight=18F,DefaultPreviewSplitWidth=50F;

  public static PanelLayout Effective(PanelLayout layout){
   var result=new PanelLayout();
   if(layout!=null){
    result.DetailWidth=layout.DetailWidth;
    result.PreviewHeight=layout.PreviewHeight;
    result.PreviewCollapsed=layout.PreviewCollapsed;
    result.DetailHeaderHeight=layout.DetailHeaderHeight;
    result.DetailImageWidth=layout.DetailImageWidth;
    result.DetailResourceHeight=layout.DetailResourceHeight;
    result.PreviewSplitWidth=layout.PreviewSplitWidth;
   }
   if(float.IsNaN(result.DetailWidth)||float.IsInfinity(result.DetailWidth))result.DetailWidth=DefaultDetailWidth;
   if(float.IsNaN(result.PreviewHeight)||float.IsInfinity(result.PreviewHeight))result.PreviewHeight=DefaultPreviewHeight;
   /* 旧 settings 没有详情内部字段，反序列化得到 0：按缺失处理回落默认，
      不能钳到下限把图头压没。 */
   if(float.IsNaN(result.DetailHeaderHeight)||float.IsInfinity(result.DetailHeaderHeight)||result.DetailHeaderHeight<=0F)result.DetailHeaderHeight=DefaultDetailHeaderHeight;
   if(float.IsNaN(result.DetailImageWidth)||float.IsInfinity(result.DetailImageWidth)||result.DetailImageWidth<=0F)result.DetailImageWidth=DefaultDetailImageWidth;
   if(float.IsNaN(result.DetailResourceHeight)||float.IsInfinity(result.DetailResourceHeight)||result.DetailResourceHeight<=0F)result.DetailResourceHeight=DefaultDetailResourceHeight;
   if(float.IsNaN(result.PreviewSplitWidth)||float.IsInfinity(result.PreviewSplitWidth)||result.PreviewSplitWidth<=0F)result.PreviewSplitWidth=DefaultPreviewSplitWidth;
   result.DetailWidth=Math.Min(MaxDetailWidth,Math.Max(MinDetailWidth,result.DetailWidth));
   result.PreviewHeight=Math.Min(MaxPreviewHeight,Math.Max(MinPreviewHeight,result.PreviewHeight));
   result.DetailHeaderHeight=Math.Min(MaxDetailHeaderHeight,Math.Max(MinDetailHeaderHeight,result.DetailHeaderHeight));
   result.DetailImageWidth=Math.Min(MaxDetailImageWidth,Math.Max(MinDetailImageWidth,result.DetailImageWidth));
   result.DetailResourceHeight=Math.Min(MaxDetailResourceHeight,Math.Max(MinDetailResourceHeight,result.DetailResourceHeight));
   /* 图头+资源表给页签内容至少留 15%：超了先压资源表、再压图头。 */
   if(result.DetailHeaderHeight+result.DetailResourceHeight>85F){
    result.DetailResourceHeight=Math.Max(MinDetailResourceHeight,85F-result.DetailHeaderHeight);
    if(result.DetailHeaderHeight+result.DetailResourceHeight>85F)result.DetailHeaderHeight=85F-result.DetailResourceHeight;
   }
   result.PreviewSplitWidth=Math.Min(MaxPreviewSplitWidth,Math.Max(MinPreviewSplitWidth,result.PreviewSplitWidth));
   return result;
  }

  public PanelLayout Copy(){return new PanelLayout{DetailWidth=DetailWidth,PreviewHeight=PreviewHeight,PreviewCollapsed=PreviewCollapsed,DetailHeaderHeight=DetailHeaderHeight,DetailImageWidth=DetailImageWidth,DetailResourceHeight=DetailResourceHeight,PreviewSplitWidth=PreviewSplitWidth};}

  public bool IsDefault {
   get{return Math.Abs(DetailWidth-DefaultDetailWidth)<0.01F&&Math.Abs(PreviewHeight-DefaultPreviewHeight)<0.01F&&!PreviewCollapsed
    &&Math.Abs(DetailHeaderHeight-DefaultDetailHeaderHeight)<0.01F&&Math.Abs(DetailImageWidth-DefaultDetailImageWidth)<0.01F
    &&Math.Abs(DetailResourceHeight-DefaultDetailResourceHeight)<0.01F&&Math.Abs(PreviewSplitWidth-DefaultPreviewSplitWidth)<0.01F;}
  }
 }
}
