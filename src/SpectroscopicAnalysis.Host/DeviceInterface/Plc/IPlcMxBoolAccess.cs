namespace SpectroscopicAnalysis.Host.DeviceInterface.Plc;

/// <summary>
/// PLC MX 区位（BOOL）读取抽象（功能码 01 读线圈）：供上层按 MX 位地址读取开关量（如设置页地址监听）。
/// 与心跳/轮询共用同一 TCP 连接与 IO 串行化（实现方保证）。
/// </summary>
public interface IPlcMxBoolAccess
{
    /// <summary>读取指定 MX 位地址的值；读取失败抛异常（消息面向界面展示）。</summary>
    Task<bool> ReadBoolAsync(string mxAddress, CancellationToken cancellationToken = default);
}
