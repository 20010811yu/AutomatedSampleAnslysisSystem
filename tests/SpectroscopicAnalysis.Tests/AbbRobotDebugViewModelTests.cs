using SpectroscopicAnalysis.Host.DeviceInterface.Abb;
using SpectroscopicAnalysis.Host.ViewModels;

namespace SpectroscopicAnalysis.Tests;

/// <summary>机器人调试面板 ViewModel 测试（配置快照/保存/手动命令收发/报文监控）。</summary>
public class AbbRobotDebugViewModelTests
{
    private static AbbRobotDebugViewModel Create(FakeAbbRobotServer? server = null, FakeDeviceSettingsService? settings = null)
    {
        return new AbbRobotDebugViewModel(
            server ?? new FakeAbbRobotServer(),
            settings ?? new FakeDeviceSettingsService(),
            new AbbConnectionOptions(),
            new FakeUiDispatcher());
    }

    [Fact]
    public void 构造后_配置表单填充设置服务快照值()
    {
        var settings = new FakeDeviceSettingsService();
        var vm = Create(settings: settings);

        var abb = settings.GetAbbOptions();
        Assert.Equal(abb.Host, vm.AbbHost);
        Assert.Equal(abb.Port, vm.AbbPort);
        Assert.Equal(abb.ConnectTimeoutMs, vm.AbbConnectTimeoutMs);
        Assert.Equal(abb.ReadWriteTimeoutMs, vm.AbbReadWriteTimeoutMs);
        Assert.Equal(abb.RetryCount, vm.AbbRetryCount);
        Assert.Equal(abb.ReconnectIntervalMs, vm.AbbReconnectIntervalMs);
        Assert.Equal(abb.PollIntervalMs, vm.AbbPollIntervalMs);
        Assert.Equal($"{vm.AbbHost}:{vm.AbbPort}", vm.ListenAddressText);
        Assert.Equal("未接入", vm.ConnectionText);
    }

    [Fact]
    public async Task 测试连接_配置合法时显示校验通过与接入状态()
    {
        var server = new FakeAbbRobotServer { Connected = true };
        var vm = Create(server: server);

        await vm.TestAbbConnectionCommand.ExecuteAsync(null);

        Assert.Null(vm.LastError);
        Assert.Contains("配置校验通过", vm.AbbTestStatus);
        Assert.Contains("已接入", vm.AbbTestStatus);
        Assert.Empty(server.SentRawLines); // 未填测试发送内容时不下发
    }

    [Fact]
    public async Task 测试连接_已接入且填发送内容时原文下发()
    {
        var server = new FakeAbbRobotServer { Connected = true };
        var vm = Create(server: server);
        vm.TestSendText = "Server wrote-";

        await vm.TestAbbConnectionCommand.ExecuteAsync(null);

        Assert.Null(vm.LastError);
        Assert.Equal(["Server wrote-"], server.SentRawLines);
        Assert.DoesNotContain("发：", vm.ReceivedText); // 接收数据区只显示机器人发来的数据
    }

    [Fact]
    public async Task 测试连接_配置非法时红字提示且不落盘()
    {
        var settings = new FakeDeviceSettingsService();
        var vm = Create(settings: settings);
        vm.AbbPort = 0; // 越界

        await vm.TestAbbConnectionCommand.ExecuteAsync(null);

        Assert.NotNull(vm.LastError);
        Assert.Contains("ABB 连接配置非法", vm.LastError);
        Assert.Null(settings.LastSaved);
    }

    [Fact]
    public async Task 收到原文行_接收数据区追加时间戳与内容()
    {
        var server = new FakeAbbRobotServer();
        var vm = Create(server: server);

        server.TriggerRawLineReceived("hello");

        Assert.Contains("收：hello", vm.ReceivedText);
    }

    [Fact]
    public void 保存_调用设置服务且PLC节原样传回并刷新表单()
    {
        var settings = new FakeDeviceSettingsService();
        var vm = Create(settings: settings);
        vm.AbbPort = 9200;

        vm.SaveAbbCommand.Execute(null);

        Assert.Null(vm.LastError);
        Assert.NotNull(settings.LastSaved);
        Assert.Equal(settings.GetPlcOptions().Port, settings.LastSaved.Value.Plc.Port); // PLC 节原样
        Assert.Equal(9200, settings.LastSaved.Value.Abb.Port);
        Assert.Equal(9200, vm.AbbPort); // ReloadFromOptions 后表单与快照一致
        Assert.Contains("已保存", vm.AbbSaveStatus);
    }

    [Fact]
    public void 保存_校验失败红字提示不落盘()
    {
        var settings = new FakeDeviceSettingsService
        {
            SaveError = () => new InvalidOperationException("[4015] ABB 连接配置非法：Port 越界（0，须 1–65535）"),
        };
        var vm = Create(settings: settings);
        vm.AbbPort = 0;

        vm.SaveAbbCommand.Execute(null);

        Assert.NotNull(vm.LastError);
        Assert.Contains("保存失败", vm.LastError);
        Assert.Null(settings.LastSaved);
        Assert.Null(vm.AbbSaveStatus);
    }

    [Fact]
    public void 收到机器人原文行_报文监控区与接收数据区更新()
    {
        var server = new FakeAbbRobotServer();
        var vm = Create(server: server);

        server.TriggerRawLineReceived("hello");

        Assert.Equal("hello", vm.LastReceivedJson);
        Assert.NotNull(vm.LastMessageTime);
        Assert.Contains("收：hello", vm.ReceivedText);
    }

    [Fact]
    public void 机器人接入断开事件_接入状态文本联动()
    {
        var server = new FakeAbbRobotServer();
        var vm = Create(server: server);

        server.TriggerConnectionChanged(true);
        Assert.True(vm.IsRobotConnected);
        Assert.Equal("已接入", vm.ConnectionText);

        server.TriggerConnectionChanged(false);
        Assert.False(vm.IsRobotConnected);
        Assert.Equal("未接入", vm.ConnectionText);
    }

    [Fact]
    public async Task 点位发送后_收到的原文行记入该行接收框_心跳不计_切换点位后记入新行()
    {
        var server = new FakeAbbRobotServer { Connected = true };
        var vm = Create(server: server);
        var a = vm.DebugPoints.First(p => p.Name == "进料带A");
        var b = vm.DebugPoints.First(p => p.Name == "货架B");

        // 未发送任何点位：收到的行不记入点位行
        server.TriggerRawLineReceived("orphan");
        Assert.Equal(string.Empty, a.ReceivedText);

        a.SendText = "cmd-a";
        await vm.SendPointCommand.ExecuteAsync(a);
        server.TriggerRawLineReceived("""{"id_command":103,"timestamp":"2026-12-21 10:00:00","data":"{\"ack_command\":200,\"accepted\":true}"}""");
        server.TriggerRawLineReceived("""{"id_command":100,"timestamp":"2026-12-21 10:00:01","data":"{\"mode\":\"AUTO\"}"}""");
        server.TriggerRawLineReceived("plain reply");

        Assert.Contains("收：{\"id_command\":103", a.ReceivedText);
        Assert.Contains("收：plain reply", a.ReceivedText);
        Assert.DoesNotContain("100", a.ReceivedText);   // 心跳状态上报不记入点位行
        Assert.DoesNotContain("orphan", a.ReceivedText);
        Assert.Equal(string.Empty, b.ReceivedText);

        // 换一个点位发送：该行接收框清空，之后的回执行记到新行
        b.SendText = "cmd-b";
        await vm.SendPointCommand.ExecuteAsync(b);
        server.TriggerRawLineReceived("""{"id_command":101,"timestamp":"2026-12-21 10:00:02","data":"{\"task_id\":\"T1\",\"success\":true}"}""");

        Assert.StartsWith("[", b.ReceivedText);
        Assert.Contains("\"id_command\":101", b.ReceivedText);
        Assert.DoesNotContain("101", a.ReceivedText);   // 旧行不再追加

        // 同一点位再次发送：接收框清空后重新记录
        await vm.SendPointCommand.ExecuteAsync(b);
        Assert.Equal(string.Empty, b.ReceivedText);
    }

    [Fact]
    public async Task 点位发送失败时_不切换当前点位()
    {
        var server = new FakeAbbRobotServer { Connected = true };
        var vm = Create(server: server);
        var a = vm.DebugPoints.First(p => p.Name == "进料带A");
        var b = vm.DebugPoints.First(p => p.Name == "铣床");

        a.SendText = "cmd-a";
        await vm.SendPointCommand.ExecuteAsync(a);

        b.SendText = "";   // 内容为空：发送被拒
        await vm.SendPointCommand.ExecuteAsync(b);
        server.TriggerRawLineReceived("reply-for-a");
        Assert.Contains("reply-for-a", a.ReceivedText);
        Assert.Equal(string.Empty, b.ReceivedText);
    }
}
