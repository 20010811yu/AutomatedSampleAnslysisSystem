using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.SampleManager;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>RackDirectory 可用架位查询测试（注册下拉选择数据源；生产样不绑定架位，仅 SCT 样占用）。</summary>
public sealed class RackDirectoryTests
{
    [Fact]
    public void AllPositions_布局为5行5列共25个架位_按行优先排序()
    {
        Assert.Equal(25, RackDirectory.AllPositions.Count);
        Assert.Equal("A01", RackDirectory.AllPositions[0]);
        Assert.Equal("A05", RackDirectory.AllPositions[4]);
        Assert.Equal("B01", RackDirectory.AllPositions[5]);
        Assert.Equal("E05", RackDirectory.AllPositions[^1]);
    }

    [Fact]
    public void AvailablePositions_空库_返回全部25个空闲架位()
    {
        var available = RackDirectory.AvailablePositions([]);

        Assert.Equal(25, available.Count);
        Assert.Equal(RackDirectory.AllPositions, available);
    }

    [Fact]
    public void AvailablePositions_标样占用_剔除对应架位()
    {
        var sct = new[] { new SctSample { SampleId = "SUS-001", RackPosition = "A01" } };

        var available = RackDirectory.AvailablePositions(sct);

        Assert.Equal(24, available.Count);
        Assert.DoesNotContain("A01", available);
    }

    [Fact]
    public void AvailablePositions_占用带空白_归一后仍剔除()
    {
        var sct = new[] { new SctSample { SampleId = "SUS-001", RackPosition = " B02 " } };

        var available = RackDirectory.AvailablePositions(sct);

        Assert.DoesNotContain("B02", available);
    }

    [Fact]
    public void AvailablePositions_空架位串_不视为占用()
    {
        var sct = new[] { new SctSample { SampleId = "SUS-001", RackPosition = null },
                           new SctSample { SampleId = "SUS-002", RackPosition = "" } };

        var available = RackDirectory.AvailablePositions(sct);

        Assert.Equal(25, available.Count);
    }

    [Fact]
    public void AvailablePositions_范围外架位码_不影响布局内可用清单()
    {
        var sct = new[] { new SctSample { SampleId = "SUS-001", RackPosition = "A12" } };

        var available = RackDirectory.AvailablePositions(sct);

        // A12 不在布局内：布局 25 位不受影响，仍全部可用
        Assert.Equal(25, available.Count);
    }
}
