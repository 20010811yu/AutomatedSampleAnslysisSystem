using System.IO;
using SpectroscopicAnalysis.Host.LoggingAlarm;
using SpectroscopicAnalysis.Host.Vision;

namespace SpectroscopicAnalysis.Tests;

/// <summary>
/// 海康 VM SDK 配置与运行时程序集解析器测试：路径拼接、防御处理、重复注册幂等性。
/// </summary>
public sealed class VmSdkAssemblyResolverTests
{
    [Fact]
    public void GetManagedProbeDirectories_返回标准ComControls与PublicFile路径()
    {
        var dirs = VmSdkAssemblyResolver.GetManagedProbeDirectories(@"D:\VisionMaster4.4.0");

        Assert.NotEmpty(dirs);
        Assert.Equal(
            Path.Combine(@"D:\VisionMaster4.4.0", "Development", "V4.x", "ComControls", "Assembly"),
            dirs[0]);
        Assert.Contains(
            Path.Combine(@"D:\VisionMaster4.4.0", "Applications", "PublicFile", "x64"),
            dirs);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GetManagedProbeDirectories_空路径返回空集合(string? installDir)
    {
        Assert.Empty(VmSdkAssemblyResolver.GetManagedProbeDirectories(installDir));
        Assert.Empty(VmSdkAssemblyResolver.GetNativeProbeDirectories(installDir));
    }

    [Fact]
    public void GetNativeProbeDirectories_包含PublicFileX64与Win64库目录()
    {
        var dirs = VmSdkAssemblyResolver.GetNativeProbeDirectories(@"D:\VisionMaster4.4.0");

        Assert.Contains(Path.Combine(@"D:\VisionMaster4.4.0", "Applications", "PublicFile", "x64"), dirs);
        Assert.Contains(Path.Combine(@"D:\VisionMaster4.4.0", "Development", "V4.x", "ComControls", "Libraries", "win64"), dirs);
    }

    [Fact]
    public void Register_不存在目录不抛异常且返回零命中()
    {
        var missingDir = Path.Combine(Path.GetTempPath(), $"NonExistentVm_{Guid.NewGuid():N}");

        var count1 = VmSdkAssemblyResolver.Register(missingDir);
        var count2 = VmSdkAssemblyResolver.Register(missingDir);

        Assert.Equal(0, count1);
        Assert.Equal(0, count2);
    }

    [Fact]
    public void VisionOptions_默认与空配置均通过校验()
    {
        new VisionOptions().Validate();
        new VisionOptions { VmInstallDir = string.Empty }.Validate();
        new VisionOptions { VmInstallDir = "   " }.Validate();
    }

    [Fact]
    public void VisionOptions_非法路径字符抛出带错误码异常()
    {
        var opts = new VisionOptions { VmInstallDir = "D:\\Bad\0Path" };

        var ex = Assert.Throws<InvalidOperationException>(() => opts.Validate());

        Assert.Contains(ErrorCodes.VisionSolutionLoadFailed.ToString(), ex.Message);
    }
}
