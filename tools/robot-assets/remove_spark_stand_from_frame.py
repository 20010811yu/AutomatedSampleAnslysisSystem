# -*- coding: utf-8 -*-
"""从 spectrometer_frame.stl 中剔除激发台压紧夹具的三角形（夹具另由 export_spectrometer.py 导出为 spark_stand.stl）。

用法（freecadcmd 运行，仅用其 Python 解释器与标准库）：
  freecadcmd.exe remove_spark_stand_from_frame.py -- <spectrometer_frame.stl> [dry|apply]

为什么不用整件重导：2026-12-22 实测 export_spectrometer.py 剔除夹具后重导，光谱仪其余部分约 4% 的三角形
会被 OCC 重新细分（同实体、同细分参数，几何等价但顶点微差），做不到与现用文件逐字节一致；
本脚本只删三角形、不改其余任何字节（文件头与三角形顺序原样保留）。

夹具：TCL16x75S(0,DMSG-1)_AllCATPart003（fenxishebei-03-00 下，2 实体），场景包围盒
X775.4~841.5 / Y-492.2~-462.2 / Z648.0~788.0。该范围内没有别的设备，按"三个顶点全部落在包围盒内"筛选。
"""
import os
import struct
import sys

STAND_MIN = (775.4, -492.2, 648.0)
STAND_MAX = (841.5, -462.2, 788.0)
TOLERANCE = 0.05          # mm：float32 写出后的顶点误差余量
EXPECTED_REMOVED = 5264   # 2026-12-22 实测：现用文件中落在夹具包围盒内的三角形数（4 个连通块 4030/1094/70/70，
                          # 网格体积 175282 ≈ CAD 实体体积 143074+32032；整件重导时同一夹具只细分出 4172 面，再次说明不能靠重导）


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    if len(args) < 2 or args[1] not in ("dry", "apply"):
        print("用法：remove_spark_stand_from_frame.py -- <spectrometer_frame.stl> [dry|apply]")
        return
    path, mode = args[0], args[1]
    data = open(path, "rb").read()
    header, count = data[:80], struct.unpack_from("<i", data, 80)[0]   # 文件头 80 字节不含三角形计数
    if len(data) != 84 + count * 50:
        print(f"!! STL 长度与三角形数不符：{path}")
        return

    lo = [v - TOLERANCE for v in STAND_MIN]
    hi = [v + TOLERANCE for v in STAND_MAX]

    def inside(t):
        return all(lo[a] <= t[k * 3 + a] <= hi[a] for k in range(3) for a in range(3))

    keep, removed = [], []
    for i in range(count):
        tri = struct.unpack_from("<9f", data, 84 + i * 50 + 12)
        (removed if inside(tri) else keep).append(data[84 + i * 50:84 + (i + 1) * 50])

    def bbox(chunks):
        xs = [v for c in chunks for v in struct.unpack_from("<9f", c, 12)]
        lo_ = [min(xs[a::3]) for a in range(3)]
        hi_ = [max(xs[a::3]) for a in range(3)]
        return "(" + ",".join(f"{v:.1f}" for v in lo_) + ")-(" + ",".join(f"{v:.1f}" for v in hi_) + ")"

    print(f"原三角形 {count}，剔除 {len(removed)}，保留 {len(keep)}")
    print(f"剔除部分包围盒 {bbox(removed)}")
    print(f"保留部分包围盒 {bbox(keep)}")
    if len(removed) != EXPECTED_REMOVED:
        print(f"!! 剔除数与实测值 {EXPECTED_REMOVED} 不符，未写入（核对夹具包围盒或文件是否已被处理）")
        return

    if mode == "dry":
        print("dry：未写入")
        return
    with open(path, "wb") as f:
        f.write(header)
        f.write(struct.pack("<i", len(keep)))
        for c in keep:
            f.write(c)
    print(f"apply：已写回 {path}（{os.path.getsize(path) / 1024:.0f} KB）")


main()
