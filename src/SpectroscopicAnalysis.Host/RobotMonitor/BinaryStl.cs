using System.IO;

namespace SpectroscopicAnalysis.Host.RobotMonitor;

/// <summary>二进制 STL 只读解析（顶点为分件自身坐标，通常即世界坐标 mm）。法线跳过——障碍高度图与遮挡分析都只用顶点。</summary>
public static class BinaryStl
{
    /// <summary>读取全部三角形（80 字节头 + 三角形数 + 每三角形 50 字节）；长度与三角形数不符时抛 <see cref="InvalidDataException"/>。</summary>
    public static IReadOnlyList<(Vec3 A, Vec3 B, Vec3 C)> ReadTriangles(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var triangleCount = BitConverter.ToInt32(bytes, 80);
        if (bytes.Length < 84 + triangleCount * 50)
        {
            throw new InvalidDataException($"STL 长度与三角形数不符：{path}");
        }

        var triangles = new (Vec3, Vec3, Vec3)[triangleCount];
        for (var i = 0; i < triangleCount; i++)
        {
            var o = 84 + i * 50 + 12;   // 跳过法线（12 字节）
            triangles[i] = (
                new Vec3(BitConverter.ToSingle(bytes, o), BitConverter.ToSingle(bytes, o + 4), BitConverter.ToSingle(bytes, o + 8)),
                new Vec3(BitConverter.ToSingle(bytes, o + 12), BitConverter.ToSingle(bytes, o + 16), BitConverter.ToSingle(bytes, o + 20)),
                new Vec3(BitConverter.ToSingle(bytes, o + 24), BitConverter.ToSingle(bytes, o + 28), BitConverter.ToSingle(bytes, o + 32)));
        }

        return triangles;
    }
}
