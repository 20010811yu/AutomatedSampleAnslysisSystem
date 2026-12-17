// net48 兼容垫片（回退自 net10.0-windows，2026-12-16）。
// 编译器合成类型（IsExternalInit/required 特性/Index/Range/内插字符串处理器等）由 PolySharp 包统一生成，
// 本文件只放 PolySharp 不覆盖的运行时类型与本地工具，不含业务逻辑。

namespace System.Runtime.CompilerServices
{
    /// <summary>net48 缺失 DefaultInterpolatedStringHandler（C# 10 内插字符串 lowered 目标，.NET 6 BCL 才内置；
    /// PolySharp 生成的版本缺 AppendFormatted(format:) 完整重载，故排除后自供完整实现）。</summary>
    [InterpolatedStringHandler]
    internal sealed class DefaultInterpolatedStringHandler
    {
        private readonly System.Text.StringBuilder _builder = new();
        private readonly IFormatProvider? _provider;

        public DefaultInterpolatedStringHandler(int literalLength, int formattedCount)
        {
        }

        public DefaultInterpolatedStringHandler(int literalLength, int formattedCount, IFormatProvider? provider)
        {
            _provider = provider;
        }

        public DefaultInterpolatedStringHandler(int literalLength, int formattedCount, IFormatProvider? provider, out bool handlerIsEmpty)
        {
            _provider = provider;
            handlerIsEmpty = false;
        }

        public void AppendLiteral(string value) => _builder.Append(value);

        public void AppendFormatted<T>(T value) => _builder.Append(FormatValue(value, null, _provider));

        public void AppendFormatted<T>(T value, string? format) => _builder.Append(FormatValue(value, format, _provider));

        public void AppendFormatted<T>(T value, int alignment) => AppendAligned(value?.ToString(), alignment, null);

        public void AppendFormatted<T>(T value, int alignment, string? format) => AppendAligned(FormatValue(value, format, _provider), alignment, format);

        public void AppendFormatted(object? value, int alignment = 0, string? format = null) => AppendAligned(FormatValue(value, format, _provider), alignment, format);

        public void AppendFormatted(string? value, int alignment = 0, string? format = null) => AppendAligned(value, alignment, format);

        /// <summary>对齐负值左对齐、正值右对齐（与 string.Format 语义一致）。</summary>
        private void AppendAligned(string? text, int alignment, string? format)
        {
            if (alignment == 0)
            {
                _builder.Append(text);
                return;
            }

            var padded = text?.PadLeft(Math.Abs(alignment)) ?? string.Empty;
            if (alignment < 0 && text is not null)
            {
                padded = text.PadRight(Math.Abs(alignment));
            }

            _builder.Append(padded);
        }

        private static string? FormatValue<T>(T value, string? format, IFormatProvider? provider)
            => value switch
            {
                null => string.Empty,
                IFormattable formattable when !string.IsNullOrEmpty(format) => formattable.ToString(format, provider),
                _ => value.ToString(),
            };

        public override string ToString() => _builder.ToString();

        public string ToStringAndClear()
        {
            var result = _builder.ToString();
            _builder.Clear();
            return result;
        }
    }
}

namespace System
{
    /// <summary>net48 缺失 string.Replace(string, string, StringComparison) 重载（netstandard2.1+ 才有）的扩展替代。</summary>
    internal static class StringNet48Extensions
    {
        public static string Replace(this string source, string oldValue, string newValue, StringComparison comparisonType)
        {
            if (source.Length == 0)
            {
                return source;
            }

            var builder = new System.Text.StringBuilder();
            var index = 0;
            while (true)
            {
                var found = source.IndexOf(oldValue, index, comparisonType);
                if (found < 0)
                {
                    builder.Append(source, index, source.Length - index);
                    break;
                }

                builder.Append(source, index, found - index).Append(newValue);
                index = found + oldValue.Length;
            }

            return builder.ToString();
        }

        /// <summary>net48 缺失 string.ReplaceLineEndings()（.NET Core 3.0+ 才有）：换行序列统一为当前平台换行符。</summary>
        public static string ReplaceLineEndings(this string source)
            => source.ReplaceLineEndings(Environment.NewLine);

        /// <summary>net48 缺失 string.ReplaceLineEndings(string)（.NET Core 3.0+ 才有）：换行序列统一替换为指定文本。</summary>
        public static string ReplaceLineEndings(this string source, string replacementText)
            => source.Replace("\r\n", replacementText).Replace("\r", replacementText).Replace("\n", replacementText);
    }

    /// <summary>net48 缺失 Math.Clamp（.NET Core 2.0+ 才有）的本地替代。</summary>
    internal static class CompatMath
    {
        public static T Clamp<T>(T value, T min, T max) where T : IComparable<T>
        {
            if (min.CompareTo(max) > 0)
            {
                throw new ArgumentException("min 大于 max");
            }

            return value.CompareTo(min) < 0 ? min : value.CompareTo(max) > 0 ? max : value;
        }
    }
}

namespace System.Diagnostics
{
    /// <summary>net48 缺失 UnreachableException（.NET 7+ BCL 才有）：标记编译器证明不可达的分支。</summary>
    internal sealed class UnreachableException : InvalidOperationException
    {
        public UnreachableException()
            : base("该代码路径被假定不可达")
        {
        }

        public UnreachableException(string? message)
            : base(message)
        {
        }
    }

    /// <summary>net48 缺失 Process.Kill(entireProcessTree) / WaitForExitAsync 的扩展替代。</summary>
    internal static class ProcessNet48Extensions
    {
        /// <summary>强制结束整个进程树（等价 Process.Kill(entireProcessTree: true)）：经 taskkill /T /F 实现。</summary>
        public static void KillTree(this Process process)
        {
            using var killer = Process.Start(new ProcessStartInfo
            {
                FileName = "taskkill",
                Arguments = $"/PID {process.Id} /T /F",
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            killer?.WaitForExit(5000);
            if (!process.HasExited)
            {
                process.Kill();
            }
        }

        /// <summary>等价 Process.WaitForExitAsync(CancellationToken)（.NET 6+ 才有）。</summary>
        public static Task WaitForExitAsyncNet48(this Process process, CancellationToken cancellationToken = default)
        {
            if (process.HasExited)
            {
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnExited(object? s, EventArgs e) => tcs.TrySetResult(true);
            process.EnableRaisingEvents = true;
            process.Exited += OnExited;
            if (process.HasExited)
            {
                process.Exited -= OnExited;
                return Task.CompletedTask;
            }

            if (cancellationToken.CanBeCanceled)
            {
                cancellationToken.Register(() =>
                {
                    process.Exited -= OnExited;
                    tcs.TrySetCanceled(cancellationToken);
                });
            }

            return tcs.Task;
        }
    }
}

namespace System.Threading.Tasks
{
    /// <summary>net48 缺失 Task.WaitAsync(CancellationToken)（.NET 6+ 才有）的本地替代：
    /// 任务完成前注册取消回调，取消即抛 OperationCanceledException（原任务继续后台运行，由上层放弃）。</summary>
    internal static class TaskNet48Extensions
    {
        public static async Task<T> WithCancellationNet48<T>(this Task<T> task, CancellationToken cancellationToken)
        {
            var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancellationToken.Register(() => canceled.TrySetResult(true));
            var completed = await Task.WhenAny(task, canceled.Task).ConfigureAwait(false);
            if (completed != task)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            return await task.ConfigureAwait(false);
        }

        /// <summary>非泛型 Task 版本（net48 TcpClient.ConnectAsync(string,int) 等返回 Task）。</summary>
        public static async Task WithCancellationNet48(this Task task, CancellationToken cancellationToken)
        {
            var canceled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancellationToken.Register(() => canceled.TrySetResult(true));
            var completed = await Task.WhenAny(task, canceled.Task).ConfigureAwait(false);
            if (completed != task)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            await task.ConfigureAwait(false);
        }
    }
}

namespace System.IO
{
    /// <summary>net48 缺失 Stream.ReadExactlyAsync（.NET 7+）：读满指定字节数，流提前关闭抛 EndOfStreamException。</summary>
    internal static class StreamNet48Extensions
    {
        public static async Task ReadExactlyNet48Async(this Stream stream, byte[] buffer, int offset, int count, CancellationToken cancellationToken = default)
        {
            var read = 0;
            while (read < count)
            {
                var n = await stream.ReadAsync(buffer, offset + read, count - read, cancellationToken).ConfigureAwait(false);
                if (n == 0)
                {
                    throw new EndOfStreamException();
                }

                read += n;
            }
        }
    }
}

namespace System.Collections.Generic
{
    /// <summary>net48 缺失 KeyValuePair.Deconstruct 扩展（netstandard2.1+/netcore 才有）：
    /// 字典遍历 `foreach var (k, v) in dict` 语法依赖。</summary>
    internal static class DictionaryNet48Extensions
    {
        public static void Deconstruct<TKey, TValue>(this KeyValuePair<TKey, TValue> pair, out TKey key, out TValue value)
        {
            key = pair.Key;
            value = pair.Value;
        }

        /// <summary>net48 缺失 CollectionExtensions.GetValueOrDefault（netstandard2.1+/netcore 才有）。</summary>
        public static TValue GetValueOrDefault<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key)
            => dictionary.TryGetValue(key, out var value) ? value : default!;

        /// <summary>net48 缺失 CollectionExtensions.GetValueOrDefault（netstandard2.1+/netcore 才有）。</summary>
        public static TValue GetValueOrDefault<TKey, TValue>(this IReadOnlyDictionary<TKey, TValue> dictionary, TKey key)
            => dictionary.TryGetValue(key, out var value) ? value : default!;

        /// <summary>net48 缺失 CollectionExtensions.TryAdd（netcore 才有）：键已存在时不覆盖返回 false。</summary>
        public static bool TryAdd<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key, TValue value)
        {
            if (dictionary.ContainsKey(key))
            {
                return false;
            }

            dictionary.Add(key, value);
            return true;
        }

        /// <summary>net48 缺失 Dictionary.Remove(key, out value)（netcore 才有）：移除并带回原值。</summary>
        public static bool Remove<TKey, TValue>(this Dictionary<TKey, TValue> dictionary, TKey key, out TValue value)
        {
            if (dictionary.TryGetValue(key, out value!))
            {
                dictionary.Remove(key);
                return true;
            }

            return false;
        }
    }
}

namespace System.Threading
{
    /// <summary>net48 缺失 PeriodicTimer（.NET 6+）的本地实现：
    /// 以可重置的 TCS + 定时器提供等价的 WaitForNextTickAsync/Dispose 语义（全项目仅 tick 等待用法）。</summary>
    internal sealed class PeriodicTimer : IDisposable
    {
        private readonly TimeSpan _period;
        private readonly Timer _timer;
        private TaskCompletionSource<bool> _tick = CreateTickSource();
        private bool _disposed;

        public PeriodicTimer(TimeSpan period)
        {
            if (period <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(period));
            }

            _period = period;
            _timer = new Timer(OnTimer, null, period, period);
        }

        /// <summary>等待下一 tick；计时器被 Dispose 或取消后返回 false（与 .NET 6 版语义一致）。</summary>
        public async Task<bool> WaitForNextTickAsync(CancellationToken cancellationToken = default)
        {
            TaskCompletionSource<bool> tick;
            lock (_timer)
            {
                if (_disposed)
                {
                    return false;
                }

                tick = _tick;
            }

            var registration = cancellationToken.Register(() => tick.TrySetResult(false));
            try
            {
                var result = await tick.Task.ConfigureAwait(false);
                return result && !_disposed;
            }
            finally
            {
                registration.Dispose();
            }
        }

        public void Dispose()
        {
            lock (_timer)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
            }

            _timer.Dispose();
            _tick.TrySetResult(false);
        }

        private void OnTimer(object? state)
        {
            TaskCompletionSource<bool> fired;
            lock (_timer)
            {
                if (_disposed)
                {
                    return;
                }

                fired = _tick;
                _tick = CreateTickSource(); // 每次 tick 换新源：慢消费者下一次等待立即返回（与 .NET 6 行为一致的“不排队但即时”语义）
            }

            fired.TrySetResult(true);
        }

        private static TaskCompletionSource<bool> CreateTickSource()
            => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

namespace SpectroscopicAnalysis.Host.Compatibility
{
    /// <summary>net48 缺失 <c>ArgumentNullException.ThrowIfNull</c> 便捷 API 的本地替代。</summary>
    internal static class Guard
    {
        /// <summary>等价 ArgumentNullException.ThrowIfNull：为 null 时抛 ArgumentNullException。</summary>
        public static T NotNull<T>(T? value, string paramName) where T : class
            => value ?? throw new ArgumentNullException(paramName);
    }

    /// <summary>net48 缺失 File.Move(string, string, bool overwrite)（netcore 才有）的本地替代。</summary>
    internal static class CompatFile
    {
        /// <summary>移动文件，目标已存在时先删除（非原子：窗口极小，写入方为上位机自身单线程路径）。</summary>
        public static void MoveOverwrite(string sourceFileName, string destFileName)
        {
            if (System.IO.File.Exists(destFileName))
            {
                System.IO.File.Delete(destFileName);
            }

            System.IO.File.Move(sourceFileName, destFileName);
        }
    }
}
