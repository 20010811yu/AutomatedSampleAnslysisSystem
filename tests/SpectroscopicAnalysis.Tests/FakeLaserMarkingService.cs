using SpectroscopicAnalysis.Host.Vision;

namespace SpectroscopicAnalysis.Tests;

/// <summary>Fake 激光打标服务：内存读写打标文本，不做文件 I/O / 进程调用。</summary>
internal sealed class FakeLaserMarkingService : ILaserMarkingService
{
    public string Content { get; set; } = string.Empty;

    public string? SwitchError { get; set; }

    /// <summary>PrintAsync 的预设返回（null = 已执行；非空 = 跳过/失败原因）。</summary>
    public string? PrintResult { get; set; }

    /// <summary>PrintAsync 收到的打标内容（测试断言用）。</summary>
    public List<string> PrintedContents { get; } = new();

    public string ReadMarkingContent() => Content;

    public bool WriteMarkingContent(string content)
    {
        Content = content;
        return true;
    }

    public Task<string?> SwitchMarkingModeAsync(string mode, CancellationToken cancellationToken = default) =>
        Task.FromResult(SwitchError);

    public Task<string?> PrintAsync(string content, CancellationToken cancellationToken = default)
    {
        PrintedContents.Add(content);
        return Task.FromResult(PrintResult);
    }

    public void LogPrintStarted(string content, string mode) { }

    public void LogPrintFinished(bool success, string? failReason = null) { }

    public void LogModeChanged(string oldMode, string newMode, bool success, string? error = null) { }

    public void LogContentChanged(string oldContent, string newContent) { }
}