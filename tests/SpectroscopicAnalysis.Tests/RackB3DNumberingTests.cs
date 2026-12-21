using SpectroscopicAnalysis.Host.RobotMonitor;
using SpectroscopicAnalysis.Host.SampleManager;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 三维货架货架B 的库位号与 CAD（D55X8-B01–B32）及货架示意图一致：
/// 每层连排 4 列、自上而下 8 层，nn = (层 − 1) × 4 + 列；列自 +X 向 −X 为 X = 220 / 120 / 20 / −80。
/// （2026-12-21 前 slots.json 按每列 4 层分块错位编号，与示意图/样品档案的编号不一致。）
/// </summary>
public sealed class RackB3DNumberingTests
{
    [Fact]
    public void 三维货架B编号_与CAD子结构编号一致_每层连排4列自上而下()
    {
        var scene = RobotSceneAssets.Current;

        foreach (var code in RackDirectory.RackBPositions)
        {
            Assert.True(scene.Slots.ContainsKey(code), $"三维货架缺少库位 {code}");
        }

        // 第 1 行（顶层）B01–B04：X = 220 / 120 / 20 / −80，高度相同；第 8 行（底层）B29–B32 同列对齐、高度最低
        Assert.Equal(220.0, scene.Slots["B01"].X, 3);
        Assert.Equal(120.0, scene.Slots["B02"].X, 3);
        Assert.Equal(20.0, scene.Slots["B03"].X, 3);
        Assert.Equal(-80.0, scene.Slots["B04"].X, 3);
        Assert.Equal(scene.Slots["B01"].Z, scene.Slots["B04"].Z, 3);
        Assert.Equal(scene.Slots["B01"].X, scene.Slots["B29"].X, 3);
        Assert.Equal(scene.Slots["B04"].X, scene.Slots["B32"].X, 3);
        Assert.True(scene.Slots["B29"].Z < scene.Slots["B01"].Z - 7 * 70, "底层应在顶层下方约 7 个层距");

        // 逐库位：行 = 层（自上而下等层距），列 = X 位置
        var layerPitch = (scene.Slots["B01"].Z - scene.Slots["B29"].Z) / 7;
        foreach (var code in RackDirectory.RackBPositions)
        {
            var n = int.Parse(code[1..]);
            var layer = (n - 1) / RackDirectory.RackBColumns;       // 0 = 顶层
            var column = (n - 1) % RackDirectory.RackBColumns;       // 0 = +X 侧
            var slot = scene.Slots[code];
            Assert.Equal(220.0 - 100.0 * column, slot.X, 3);
            Assert.True(Math.Abs(slot.Z - (scene.Slots["B01"].Z - layerPitch * layer)) < 1.0, $"{code} 高度 {slot.Z} 与第 {layer + 1} 层不符");
        }
    }
}
