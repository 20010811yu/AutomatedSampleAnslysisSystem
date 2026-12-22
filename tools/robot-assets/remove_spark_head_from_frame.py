# -*- coding: utf-8 -*-
"""从 spectrometer_frame.stl 中剔除激发台台面上方的电极头组件三角形，另存为 scene/spark_head.stl（悬空设备，浅灰不变色）。

用法（freecadcmd 运行，仅用其 Python 解释器与标准库）：
  freecadcmd.exe remove_spark_head_from_frame.py -- <spectrometer_frame.stl> <输出 spark_head.stl> [dry|apply]

背景：激发台台面（jifashenbei-001 顶板上表面 Z532.8）正上方悬着两组设备——压紧夹具（已拆为 spark_stand.stl）与电极头组件。
碰撞高度图每格按"自地面起算的实心柱"记录，会把电极头组件下方的台面通道整格堵死，机器人无法持样到达激发点位；
按包围盒把这些三角形移到独立分件后，碰撞模型按悬空设备逐格记底面高度，其下方 Z533~647 恢复为可通过的台面通道。
同 remove_spark_stand_from_frame.py：只删三角形、不改其余任何字节（文件头 80 字节与三角形顺序原样保留）。

电极头组件（1218.FCStd fenxishebei-03-00 下，均在台面上方悬空安装）：
  35HSH6403-L1\\级 的全部子件（35HS 电机 35HSH6403-8-500、CQ0020/RF0026/RZ0027-L1、LM312-L001/L003、
  61901ZZ-C&U001 轴承、6199RS-P6-L0xx 同步带轮），合并包围盒 X755.4~822.5 / Y-460.2~-408.6 / Z647.0~736.1（电机后端盖曲面细分后伸到 X754.2，剔除盒 X 下限取 753.0）；
  YUF-D13-L35 下 SOLID009：X802.5~816.5 / Y-449.3~-435.2 / Z563.4~599.6。
支架 Symmetry of fenxishebei-03-06（X747~762 / Y-500~-462，向下伸到台面以下）与两盒均不相交，保留在光谱仪结构内。
"""
import os
import struct
import sys

BOXES = [
    # (最小角, 最大角)
    ((753.0, -460.2, 645.0), (825.0, -404.0, 738.5)),   # 比 CAD 包围盒四周留 2~4mm：曲面细分顶点会略超出 OCC 包围盒（实测 X754.2、Y-408.5、Z732）
    ((800.5, -451.3, 561.4), (818.5, -433.2, 601.6)),   # SOLID009 四周留 2mm
]
TOLERANCE = 0.05          # mm：float32 写出后的顶点误差余量
EXPECTED_REMOVED = 14192  # 2026-12-22 实测（54 个连通块，逐一对应上述 CAD 实体，包围盒完全落在两盒内；含曲面细分后略超出 CAD 包围盒的 30+44 面）


def main():
    args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
    if len(args) < 3 or args[2] not in ("dry", "apply"):
        print("用法：remove_spark_head_from_frame.py -- <spectrometer_frame.stl> <输出 spark_head.stl> [dry|apply]")
        return
    path, out_path, mode = args[0], args[1], args[2]
    data = open(path, "rb").read()
    header, count = data[:80], struct.unpack_from("<i", data, 80)[0]   # 文件头 80 字节不含三角形计数
    if len(data) != 84 + count * 50:
        print(f"!! STL 长度与三角形数不符：{path}")
        return

    ranges = [([lo[i] - TOLERANCE for i in range(3)], [hi[i] + TOLERANCE for i in range(3)]) for lo, hi in BOXES]

    def inside(t):
        return any(lo[0] <= t[0] <= hi[0] and lo[1] <= t[1] <= hi[1] and lo[2] <= t[2] <= hi[2]
                   and lo[0] <= t[3] <= hi[0] and lo[1] <= t[4] <= hi[1] and lo[2] <= t[5] <= hi[2]
                   and lo[0] <= t[6] <= hi[0] and lo[1] <= t[7] <= hi[1] and lo[2] <= t[8] <= hi[2]
                   for lo, hi in ranges)

    keep, removed = [], []
    for i in range(count):
        chunk = data[84 + i * 50:84 + (i + 1) * 50]
        (removed if inside(struct.unpack_from("<9f", chunk, 12)) else keep).append(chunk)

    def bbox(chunks):
        xs = [v for c in chunks for v in struct.unpack_from("<9f", c, 12)]
        lo_ = [min(xs[a::3]) for a in range(3)]
        hi_ = [max(xs[a::3]) for a in range(3)]
        return "(" + ",".join(f"{v:.1f}" for v in lo_) + ")-(" + ",".join(f"{v:.1f}" for v in hi_) + ")"

    print(f"原三角形 {count}，剔除 {len(removed)}，保留 {len(keep)}")
    print(f"剔除部分包围盒 {bbox(removed)}")
    print(f"保留部分包围盒 {bbox(keep)}")
    if not removed:
        print("!! 没有可剔除的三角形，未写入（文件可能已被处理）")
        return
    if len(removed) != EXPECTED_REMOVED:
        print(f"!! 剔除数与登记值 {EXPECTED_REMOVED} 不符，未写入")
        return

    if mode == "dry":
        print("dry：未写入")
        return
    with open(path, "wb") as f:
        f.write(header)
        f.write(struct.pack("<i", len(keep)))
        for c in keep:
            f.write(c)
    with open(out_path, "wb") as f:
        f.write(b"spark_head: excitation electrode head, split from spectrometer_frame 2026-12-22".ljust(80, b" "))
        f.write(struct.pack("<i", len(removed)))
        for c in removed:
            f.write(c)
    print(f"apply：已写回 {path}（{os.path.getsize(path) / 1024:.0f} KB），输出 {out_path}（{os.path.getsize(out_path) / 1024:.0f} KB）")


main()
