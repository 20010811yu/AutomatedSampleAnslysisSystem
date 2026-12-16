# -*- coding: utf-8 -*-
"""法兰盘 FK 正解 + 工位关节角搜索工具。

rig 关节轴定义（世界系，mm，与 rig.json/pose_test.py 一致）：
法兰盘中心点（wrist_disk 中心）home 位姿约 (530.5, 0, 889.1)。
用法：
  python fk_tool.py                     # 打印各预设关节角的法兰位置
  python fk_tool.py search              # 对每个虚拟工位做 (J2,J3,J5) 网格搜索
"""
import math
import sys

import numpy as np

JOINTS = {
    "J1": {"p": (0.0, 0.0, 0.0), "d": (0.0, 0.0, 1.0)},
    "J2": {"p": (61.5, 0.0, 230.0), "d": (0.0, 1.0, 0.0)},
    "J3": {"p": (20.0, 0.0, 880.0), "d": (0.0, 1.0, 0.0)},
    "J4": {"p": (288.0, 0.0, 889.0), "d": (1.0, 0.0, 0.0)},
    "J5": {"p": (500.0, 0.0, 889.0), "d": (0.0, 1.0, 0.0)},
    "J6": {"p": (528.0, 0.0, 889.0), "d": (1.0, 0.0, 0.0)},
}

FLANGE_HOME = np.array([530.5, 0.0, 889.1])

# 虚拟工位布局（世界系 mm；方位角 = J1 目标角度，deg）
STATIONS = {
    # 名称: (方位角, 目标半径 r, 工作高度 z，标记位 x,y 由方位角+半径推出)
    "抓取位":   {"az": -38.0, "r": 620.0, "z": 320.0},
    "SCT放置位": {"az": -14.0, "r": 640.0, "z": 560.0},
    "光谱仪位":  {"az":  10.0, "r": 560.0, "z": 500.0},
    "归档位":   {"az":  28.0, "r": 620.0, "z": 300.0},
    "铣削位":   {"az":  44.0, "r": 600.0, "z": 430.0},
}


def rotation_matrix(axis_deg, pivot, direction):
    """绕过 pivot 的 axis 旋转（Rodrigues），返回 (R, t)：p' = R @ p + t。"""
    axis = np.array(direction, dtype=float)
    axis /= np.linalg.norm(axis)
    ang = math.radians(axis_deg)
    c, s = math.cos(ang), math.sin(ang)
    K = np.array([[0, -axis[2], axis[1]], [axis[2], 0, -axis[0]], [-axis[1], axis[0], 0]])
    R = np.eye(3) + s * K + (1 - c) * (K @ K)
    pivot = np.array(pivot, dtype=float)
    t = pivot - R @ pivot
    return R, t


def flange_position(j1, j2, j3, j4, j5, j6) -> np.ndarray:
    p = FLANGE_HOME.copy()
    for name, ang in (("J1", j1), ("J2", j2), ("J3", j3), ("J4", j4), ("J5", j5), ("J6", j6)):
        if ang == 0:
            continue
        cfg = JOINTS[name]
        R, t = rotation_matrix(ang, cfg["p"], cfg["d"])
        p = R @ p + t
    return p


def search_station(target: np.ndarray, az: float):
    """两轮网格搜索 (J2,J3,J5)：粗扫后细化（J1 固定为方位角，J4=J6=0）。"""
    best = None
    for j2 in np.arange(-80, 86, 2.5):
        for j3 in np.arange(-80, 61, 2.5):
            for j5 in np.arange(-50, 116, 2.5):
                p = flange_position(az, j2, j3, 0, j5, 0)
                err = float(np.linalg.norm(p - target))
                if best is None or err < best[0]:
                    best = (err, j2, j3, j5, p.copy())
    # 细化：在最优解 ±4° 内 0.5° 步进
    _, b2, b3, b5, _ = best
    fine = best
    for j2 in np.arange(b2 - 4, b2 + 4.01, 0.5):
        for j3 in np.arange(b3 - 4, b3 + 4.01, 0.5):
            for j5 in np.arange(b5 - 4, b5 + 4.01, 0.5):
                p = flange_position(az, j2, j3, 0, j5, 0)
                err = float(np.linalg.norm(p - target))
                if err < fine[0]:
                    fine = (err, j2, j3, j5, p.copy())
    return fine


def main() -> int:
    if len(sys.argv) > 1 and sys.argv[1] == "search":
        for name, cfg in STATIONS.items():
            az = cfg["az"]
            marker = np.array([cfg["r"] * math.cos(math.radians(az)),
                               cfg["r"] * math.sin(math.radians(az)),
                               cfg["z"]])
            # 工作姿态（法兰落到标记）与接近姿态（标记上方 140mm）
            for suffix, dz in (("工作", 0.0), ("接近", 140.0)):
                target = marker + np.array([0, 0, dz])
                err, j2, j3, j5, p = search_station(target, az)
                print(f"{name}{suffix}: J1={az}, J2={j2:.1f}, J3={j3:.1f}, J5={j5:.1f}  "
                      f"落点({p[0]:.0f},{p[1]:.0f},{p[2]:.0f}) 误差={err:.0f}mm")
        # 打印标记坐标
        print("--- 标记坐标 ---")
        for name, cfg in STATIONS.items():
            az = math.radians(cfg["az"])
            print(f"{name}: 标记=({cfg['r'] * math.cos(az):.0f}, {cfg['r'] * math.sin(az):.0f}, {cfg['z']:.0f})")
        return 0

    # 默认：打印若干参考位姿的法兰位置
    poses = {
        "home": (0, 0, 0, 0, 0, 0),
        "demo": (45, -25, -35, 0, 30, 0),
    }
    for name, p in poses.items():
        fp = flange_position(*p)
        print(f"{name}: 法兰=({fp[0]:.0f},{fp[1]:.0f},{fp[2]:.0f})")
    return 0


if __name__ == "__main__":
    sys.exit(main())
