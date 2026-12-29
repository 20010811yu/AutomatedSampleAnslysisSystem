using SpectroscopicAnalysis.Host.LoggingAlarm;

namespace SpectroscopicAnalysis.Tests;

/// <summary>全流程系统日志假件：线程安全记录（类目, 内容, 等级），供断言序列步骤顺序与告警（如机器人视觉拍照握手）。</summary>
internal sealed class FakeSystemLogCollector : ISystemLogCollector
{
    private readonly object _gate = new();
    private readonly List<SystemLogEntry> _entries = new();

    /// <summary>按写入顺序的日志快照（与真实实现「最新在前」不同，便于断言先后顺序）。</summary>
    public IReadOnlyList<SystemLogEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToList();
            }
        }
    }

    public event Action? EntryLogged;

    public void Log(string category, string message, string level = "Info")
    {
        lock (_gate)
        {
            _entries.Add(new SystemLogEntry { Time = DateTime.Now, Category = category, Message = message, Level = level });
        }

        EntryLogged?.Invoke();
    }

    public IReadOnlyList<SystemLogEntry> GetEntries() => Entries;
}
