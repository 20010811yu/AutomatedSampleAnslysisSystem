using SpectroscopicAnalysis.Host.Data.Models;
using SpectroscopicAnalysis.Host.DeviceInterface.Plc;
using SpectroscopicAnalysis.Host.SampleManager;
using SpectroscopicAnalysis.Host.ViewModels;
using Xunit;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 三维监控进料放料位跟随 PLC 进料有料标志（MB3016 手动进料位 / MB3018 进料带B / MB3020 进料带A）用例：
/// 有料位显示生产样、无料/未知位不显示、货架库位不受影响；未注入标志保持旧常驻行为；档案刷新套用最新标志。
/// </summary>
public class RobotFeedMaterialTests
{
    /// <summary>构造三维监控 VM（FakeUiDispatcher 同步执行，标志事件与档案刷新即时生效）。</summary>
    private static RobotAnimationViewModel CreateVm(FakePlcFeedMaterialStatus? feed = null, FakeSampleRepository? samples = null)
    {
        var notifier = new SampleDataChangeNotifier();
        return feed is null
            ? new RobotAnimationViewModel(new FakeUiDispatcher(), samples ?? new FakeSampleRepository(), notifier)
            : new RobotAnimationViewModel(new FakeUiDispatcher(), samples ?? new FakeSampleRepository(), notifier, feedMaterial: feed);
    }

    [Fact]
    public void 进料有料标志_有料位显示无料位隐藏_货架库位不受影响()
    {
        var samples = new FakeSampleRepository();
        samples.Store.Add(new SctSample
        {
            SampleId = "CTL-001", SampleType = SampleType.Control, RackPosition = "A05",
            Status = SampleStatus.Normal, IsActive = true, CurrentThickness = 10, MinThickness = 5, MaxUsageCount = 30,
        });
        var feed = new FakePlcFeedMaterialStatus();
        var vm = CreateVm(feed, samples);
        vm.RefreshSlotStates();

        // MB3016 手动进料位=有料 / MB3020 进料带A=有料 / MB3018 进料带B=无料
        feed.Publish(new PlcFeedMaterialState(ManualFeed: true, FeedBeltA: true, FeedBeltB: false));

        Assert.Equal(RackSlotItem.StateProduction, vm.SlotStates[RobotAnimationViewModel.ManualFeedCode]);
        Assert.Equal(RackSlotItem.StateProduction, vm.SlotStates[RobotAnimationViewModel.FeedACode]);
        Assert.False(vm.SlotStates.ContainsKey(RobotAnimationViewModel.FeedBCode));
        // 货架库位占用不随进料标志变化
        Assert.Equal(RackSlotItem.StateNormal, vm.SlotStates["A05"]);
    }

    [Fact]
    public void 进料标志未知_三处都不显示_转未知即隐藏()
    {
        var feed = new FakePlcFeedMaterialStatus();
        var vm = CreateVm(feed);
        vm.RefreshSlotStates();

        // 启动后尚未读到（未知）：三处不显示
        Assert.DoesNotContain(RobotAnimationViewModel.ManualFeedCode, vm.SlotStates.Keys);
        Assert.DoesNotContain(RobotAnimationViewModel.FeedACode, vm.SlotStates.Keys);
        Assert.DoesNotContain(RobotAnimationViewModel.FeedBCode, vm.SlotStates.Keys);

        // 读到已知 → 按值显示；再转未知（离线/读取失败）→ 全部隐藏
        feed.Publish(new PlcFeedMaterialState(false, true, false));
        Assert.Equal(RackSlotItem.StateProduction, vm.SlotStates[RobotAnimationViewModel.FeedACode]);
        Assert.False(vm.SlotStates.ContainsKey(RobotAnimationViewModel.ManualFeedCode));
        Assert.False(vm.SlotStates.ContainsKey(RobotAnimationViewModel.FeedBCode));

        feed.Publish(null);
        Assert.DoesNotContain(RobotAnimationViewModel.ManualFeedCode, vm.SlotStates.Keys);
        Assert.DoesNotContain(RobotAnimationViewModel.FeedACode, vm.SlotStates.Keys);
        Assert.DoesNotContain(RobotAnimationViewModel.FeedBCode, vm.SlotStates.Keys);
    }

    [Fact]
    public void 未注入进料标志_三处保持常驻生产样()
    {
        var vm = CreateVm();

        // 纯三维演示/单元测试路径：保持既有常驻生产样行为
        Assert.Equal(RackSlotItem.StateProduction, vm.SlotStates[RobotAnimationViewModel.ManualFeedCode]);
        Assert.Equal(RackSlotItem.StateProduction, vm.SlotStates[RobotAnimationViewModel.FeedACode]);
        Assert.Equal(RackSlotItem.StateProduction, vm.SlotStates[RobotAnimationViewModel.FeedBCode]);
    }

    [Fact]
    public void 样品档案刷新_套用刷新时刻的最新进料标志()
    {
        var feed = new FakePlcFeedMaterialStatus();
        var vm = CreateVm(feed);
        feed.Publish(new PlcFeedMaterialState(true, false, false));

        // 档案刷新重算占用：进料位按刷新时刻的最新标志（赋值在 UI 线程套用，不用刷新开始时的快照覆盖）
        vm.RefreshSlotStates();

        Assert.Equal(RackSlotItem.StateProduction, vm.SlotStates[RobotAnimationViewModel.ManualFeedCode]);
        Assert.False(vm.SlotStates.ContainsKey(RobotAnimationViewModel.FeedACode));
        Assert.False(vm.SlotStates.ContainsKey(RobotAnimationViewModel.FeedBCode));
    }
}
