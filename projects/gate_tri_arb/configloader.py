# -*- coding: utf-8 -*-
"""
配置加载：内置默认值 + 程序目录下的 config.json 覆盖。

打包成 exe 后，config.json 会自动生成在 exe 同目录，
用户改这个文件即可，不用重新打包。
"""

import json
import os
import sys

from config import CONFIG


def app_dir():
    """exe 所在目录；源码运行时是本文件所在目录。"""
    if getattr(sys, "frozen", False):
        return os.path.dirname(os.path.abspath(sys.executable))
    return os.path.dirname(os.path.abspath(__file__))


def _deep_merge(base, override):
    for key, value in override.items():
        if isinstance(value, dict) and isinstance(base.get(key), dict):
            _deep_merge(base[key], value)
        else:
            base[key] = value
    return base


def config_path():
    return os.path.join(app_dir(), "config.json")


def load_config(write_template=True):
    cfg = json.loads(json.dumps(CONFIG))          # 深拷贝内置默认值
    path = config_path()

    if os.path.exists(path):
        try:
            with open(path, "r", encoding="utf-8") as fh:
                user_cfg = json.load(fh)
            _deep_merge(cfg, user_cfg)
        except Exception as exc:
            print(f"[警告] 读取 {path} 失败，改用内置默认值：{exc}")
    elif write_template:
        try:
            with open(path, "w", encoding="utf-8") as fh:
                json.dump(cfg, fh, ensure_ascii=False, indent=2)
            print(f"已生成配置文件：{path}")
        except Exception as exc:
            print(f"[警告] 写不出 config.json：{exc}")

    return cfg


def resolve_path(cfg, key):
    """把相对路径解析到 exe 目录，避免双击运行时日志跑到奇怪的地方。"""
    value = cfg.get(key) or ""
    if value and not os.path.isabs(value):
        return os.path.join(app_dir(), value)
    return value
