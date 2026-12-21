# 液态玻璃来源说明

参考实现：bilalgursen/liquid-glass（https://github.com/bilalgursen/liquid-glass，
文档 https://liquidglass.onemorethink.dev/docs），MIT 许可证，见同目录 LICENSE。

本目录的 WebGL2 折射引擎按其光学模型在本仓内实现：SDF 胶囊几何、
边缘带宽内沿法线折射采样、色散分通道采样、高斯模糊、rim 内高光。
参考数值：blur 8、折射 16px、带宽 18、色散 0.3。

注：上游仓库在本机克隆后被执行风险检查拦截（克隆内容不可复制/运行），
故未 verbatim 复制上游文件；引擎为按公开文档与数值独立实现，
出处与许可证在此保留。待协调确认后可再评估 verbatim 接入上游组件。
