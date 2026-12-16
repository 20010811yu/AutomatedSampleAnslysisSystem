# -*- coding: utf-8 -*-
"""关节旋转测试渲染：验证 rig 关节轴估计是否合理。

对分件施加 J1..J6 旋转后合并渲染三视图，检查关节处是否脱开/穿模。
"""
import math
import os
import struct
import sys

import numpy as np
from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
STL_DIR = os.path.join(HERE, "out")

# 关节轴估计（世界坐标 mm）：轴向下一点 + 方向向量
JOINTS = {
    "J1": {"p": (0.0, 0.0, 0.0), "d": (0.0, 0.0, 1.0)},
    "J2": {"p": (61.5, 0.0, 230.0), "d": (0.0, 1.0, 0.0)},
    "J3": {"p": (20.0, 0.0, 880.0), "d": (0.0, 1.0, 0.0)},
    "J4": {"p": (288.0, 0.0, 889.0), "d": (1.0, 0.0, 0.0)},
    "J5": {"p": (500.0, 0.0, 889.0), "d": (0.0, 1.0, 0.0)},
    "J6": {"p": (528.0, 0.0, 889.0), "d": (1.0, 0.0, 0.0)},
}

# 分件 → 所属关节组（该组及以上关节带动它；static = 固定）
PART_GROUPS = {
    "base_column.stl": None,
    "upper_arm.stl": "J1",
    "lower_arm.stl": "J2",
    "housing.stl": "J3",
    "wrist_tubular.stl": "J4",
    "wrist_tilt.stl": "J5",
    "wrist_disk.stl": "J6",
}

CHAIN = ["J1", "J2", "J3", "J4", "J5", "J6"]


def load(p):
    with open(p, "rb") as f:
        f.read(80)
        (n,) = struct.unpack("<I", f.read(4))
        a = np.frombuffer(f.read(n * 50), dtype=np.uint8).reshape(n, 50)
        return a[:, 12:48].copy().view("<f4").reshape(n, 3, 3).astype(np.float64)


def rot_matrix(axis_deg: float, pivot, direction) -> np.ndarray:
    axis = np.array(direction, dtype=np.float64)
    axis /= np.linalg.norm(axis)
    k = axis * math.radians(axis_deg)
    # Rodrigues 公式
    K = np.array([[0, -k[2], k[1]], [k[2], 0, -k[0]], [-k[1], k[0], 0]])
    R = np.eye(3) + math.sin(math.radians(axis_deg)) * 0  # 占位，下面用标准公式
    c, s = math.cos(math.radians(axis_deg)), math.sin(math.radians(axis_deg))
    R = np.eye(3) + s * K + (1 - c) * (K @ K)
    T = np.eye(4)
    T[:3, :3] = R
    T[:3, 3] = np.array(pivot) - R @ np.array(pivot)
    return T


def apply_pose(tris: np.ndarray, group: str, pose: dict) -> np.ndarray:
    """按运动链顺序，对 group 及其上游关节依次施加旋转。"""
    idx = CHAIN.index(group) if group in CHAIN else -1
    v = tris  # (n,3,3)
    for j in CHAIN[: idx + 1]:
        ang = pose.get(j, 0.0)
        if ang == 0.0:
            continue
        T = rot_matrix(ang, JOINTS[j]["p"], JOINTS[j]["d"])
        homo = np.concatenate([v.reshape(-1, 3), np.ones((v.size // 3, 1))], axis=1)
        homo = homo @ T.T
        v = homo[:, :3].reshape(-1, 3, 3)
    return v


def render(draw, tris, ix, iy, iz, ox, view, pad):
    vv = tris[:, :, [ix, iy]]
    depth = tris[:, :, iz].mean(axis=1)
    order = np.argsort(depth)
    lo = vv.reshape(-1, 2).min(axis=0)
    hi = vv.reshape(-1, 2).max(axis=0)
    span = (hi - lo).max()
    scale = (view - 2 * pad) / span
    center = (lo + hi) / 2
    off = np.array([ox + view / 2, view / 2 + pad])
    pts = (vv - center) * scale
    pts[:, :, 1] *= -1
    pts += off
    for k in order:
        draw.polygon([tuple(p) for p in pts[k]], fill=(150, 160, 175))


def main() -> int:
    poses = [
        {"name": "home", "pose": {}},
        {"name": "j2_neg30", "pose": {"J2": -30}},
        {"name": "j3_pos40", "pose": {"J3": 40}},
        {"name": "demo", "pose": {"J1": 45, "J2": -25, "J3": -35, "J5": 30}},
    ]
    meshes = {}
    for name, group in PART_GROUPS.items():
        t = load(os.path.join(STL_DIR, name))
        if len(t) > 20000:
            t = t[::len(t) // 20000]
        meshes[name] = (t, group)

    out_dir = os.path.join(HERE, "preview", "pose")
    os.makedirs(out_dir, exist_ok=True)
    VIEW, PAD = 620, 28
    for item in poses:
        img = Image.new("RGB", (VIEW * 2 + PAD * 3, VIEW + 2 * PAD), (255, 255, 255))
        d = ImageDraw.Draw(img)
        pieces = []
        for name, (t, group) in meshes.items():
            pieces.append(apply_pose(t, group, item["pose"]))
        tris = np.concatenate(pieces)
        render(d, tris, 0, 2, 1, PAD, VIEW, PAD)
        render(d, tris, 1, 2, 0, PAD * 2 + VIEW, VIEW, PAD)
        img.save(os.path.join(out_dir, item["name"] + ".png"))
        print("[姿态]", item["name"])
    return 0


if __name__ == "__main__":
    sys.exit(main())
