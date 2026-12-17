namespace SpectroscopicAnalysis.Host.DeviceInterface.Plc;

/// <summary>
/// PLC 线圈写入抽象（功能码 05 写单线圈）：供上层按 MX 位地址下发开/关控制
/// （如相机灯 MX200.6 亮/灭），与轮询/心跳共用同一 TCP 连接与 IO 串行化（实现方保证）。
/// </summary>
public interface IPlcCoilWriter
{
    /// <summary>向指定 MX 位地址写入单个线圈值；写入失败抛异常（消息面向界面展示）。</summary>
    Task WriteCoilAsync(string mxAddress, bool value, CancellationToken cancellationToken = default);
}
