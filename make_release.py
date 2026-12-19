# -*- coding: utf-8 -*-
import os
import shutil
import zipfile
import json
import hashlib
import re

base_dir = os.path.dirname(os.path.abspath(__file__))
out_dir = os.path.join(base_dir, "发布成果物")
stage_dir = os.path.join(out_dir, "XY工具箱_纯净独立绿色版")

print("=" * 60)
print("  XY工具箱 · 商业级纯净发布与更新包一键生成")
print("=" * 60)

# 1. 确保核心 DLL 存在
dll_path = os.path.join(base_dir, "XY_Toolbox.dll")
if not os.path.exists(dll_path):
    print("[-] 错误：缺少核心 XY_Toolbox.dll，请先编译！")
    exit(1)

# 2. 读取版本号
version = "1.0.1"
ver_json = os.path.join(base_dir, "version.json")
if os.path.exists(ver_json):
    try:
        with open(ver_json, "r", encoding="utf-8") as f:
            data = json.load(f)
            version = data.get("version", data.get("Version", "1.0.2"))
    except Exception as e:
        print("[!] 读取版本号提示:", e)

print(f"[+] 当前发布版本: v{version}")

# 2.1 检查 UpdateService.cs 与 version.json 版本一致性
update_svc_path = os.path.join(base_dir, "UpdateService.cs")
if os.path.exists(update_svc_path) and os.path.exists(ver_json):
    try:
        with open(ver_json, "r", encoding="utf-8") as f:
            v_check = json.load(f)
        with open(update_svc_path, "r", encoding="utf-8") as f:
            svc_text = f.read()
        m_ver = re.search(r'CURRENT_VERSION\s*=\s*"([^"]+)"', svc_text)
        m_code = re.search(r'CURRENT_VERSION_CODE\s*=\s*(\d+)', svc_text)
        if m_ver and m_code:
            if m_ver.group(1) != str(v_check.get("version", "")) or int(m_code.group(1)) != int(v_check.get("version_code", 0)):
                print(f"[!] 版本不一致警告: UpdateService.cs ({m_ver.group(1)}/{m_code.group(1)}) != version.json ({v_check.get('version')}/{v_check.get('version_code')})")
    except Exception:
        pass

# 3. 准备目录
if os.path.exists(out_dir):
    try:
        shutil.rmtree(out_dir)
    except:
        pass
os.makedirs(stage_dir, exist_ok=True)

# 4. 白名单文件清单 (绝对隔离所有 .cs 源码与私有文件)
white_list = [
    "XY_Toolbox.dll",
    "autoload.lsp",
    "shortcuts.lsp",
    "shortcuts.ini",
    "xy_block_erase.lsp",
    "cmd_config.ini",
    "version.json",
    "layer_mapping_rules.csv",
    "app_logo_white.png",
    "app_pure_transparent.ico",
    "install.ps1",
    "uninstall.ps1",
    "【一键安装】双击即可永久使用.bat",
    "【一键升级并重启CAD】.bat",
    "【一键卸载】彻底清理还原.bat",
    "使用说明与快捷键速查.txt",
    "README.txt",
    "LICENSE"
]

# 4.1 提取核心 DLL (仅打包母体与当前最新代号 DLL，不打包陈旧版本)
shutil.copy2(os.path.join(base_dir, "XY_Toolbox.dll"), os.path.join(stage_dir, "XY_Toolbox.dll"))
ver_code = "105"
if os.path.exists(ver_json):
    try:
        with open(ver_json, "r", encoding="utf-8") as f:
            v_data = json.load(f)
            ver_code = str(v_data.get("version_code", "105"))
    except:
        pass
ver_dll_name = f"XY_Toolbox_{ver_code}.dll"
if os.path.exists(os.path.join(base_dir, ver_dll_name)):
    shutil.copy2(os.path.join(base_dir, ver_dll_name), os.path.join(stage_dir, ver_dll_name))

copied = 0
for filename in white_list:
    src = os.path.join(base_dir, filename)
    if os.path.exists(src):
        shutil.copy2(src, os.path.join(stage_dir, filename))
        copied += 1

print(f"[OK] 成功提取 {copied} 个核心运行时文件 (源码100%安全隔离)")

# 4.2 同步打包扩展子模块运行时 DLL（LinetypeMaker / ProjectSync / DynamicIsland）
sub_plugins = [
    ("LinetypeMaker", "XY_LinetypeMaker.dll"),
    ("ProjectSync", "XY_ProjectSync.dll"),
    ("DynamicIsland", "CadDynamicIsland.dll"),
]
for sub_dir, dll_name in sub_plugins:
    candidates = [os.path.join(base_dir, sub_dir, dll_name)]
    if sub_dir == "DynamicIsland":
        candidates = [
            os.path.join(base_dir, "CadDynamicIsland", "bin", "Release", "net48", dll_name),
            os.path.join(base_dir, sub_dir, dll_name + ".upd"),
            os.path.join(base_dir, sub_dir, dll_name),
        ]
    existing = [p for p in candidates if os.path.exists(p)]
    if existing:
        src_sub_dll = max(existing, key=lambda p: os.path.getmtime(p))
        dst_sub_dir = os.path.join(stage_dir, sub_dir)
        os.makedirs(dst_sub_dir, exist_ok=True)
        shutil.copy2(src_sub_dll, os.path.join(dst_sub_dir, dll_name))
        print(f"[OK] 已纳入子插件: {sub_dir}\\{dll_name} (来源: {os.path.relpath(src_sub_dll, base_dir)})")

# 4.3 若存在灵动岛命令清单，一并纳入
island_manifest = os.path.join(base_dir, "DynamicIsland", "xy_toolbox_commands.txt")
if os.path.exists(island_manifest):
    dst_island_dir = os.path.join(stage_dir, "DynamicIsland")
    os.makedirs(dst_island_dir, exist_ok=True)
    shutil.copy2(island_manifest, os.path.join(dst_island_dir, "xy_toolbox_commands.txt"))
    print("[OK] 已纳入灵动岛命令清单: DynamicIsland\\xy_toolbox_commands.txt")

# 5. 生成供初次分发的完整商业独立版 ZIP
full_zip_name = f"XY工具箱_v{version}_完整绿色独立版.zip"
full_zip_path = os.path.join(out_dir, full_zip_name)
with zipfile.ZipFile(full_zip_path, "w", zipfile.ZIP_DEFLATED) as zf:
    for root, dirs, files in os.walk(stage_dir):
        for f in files:
            full_f = os.path.join(root, f)
            rel_f = os.path.relpath(full_f, out_dir)
            zf.write(full_f, rel_f)
print(f"[★] 完整独立分发包已生成: 发布成果物\\{full_zip_name}")

# 6. 生成供 GitHub Release 和 在线更新专用的纯净补丁包
# 注意：子插件 DLL 在线热更新包中以 .dll.upd 形态打包，确保兼容旧版 UpdateService 且无锁平滑替换
update_zip_name = "XY_Toolbox_Update.zip"
update_zip_path = os.path.join(out_dir, update_zip_name)
with zipfile.ZipFile(update_zip_path, "w", zipfile.ZIP_DEFLATED) as zf:
    for root, dirs, files in os.walk(stage_dir):
        for f in files:
            full_f = os.path.join(root, f)
            rel_f = os.path.relpath(full_f, stage_dir)
            if os.sep in rel_f or "/" in rel_f:
                if f.lower().endswith(".dll"):
                    rel_f = rel_f + ".upd"
            zf.write(full_f, rel_f)
print(f"[★] 在线升级补丁包已生成: 发布成果物\\{update_zip_name}")

# 6.1 自动计算补丁包 SHA-256 并写入根目录 version.json，供客户端完整性校验
if os.path.exists(update_zip_path) and os.path.exists(ver_json):
    try:
        sha256_hash = hashlib.sha256()
        with open(update_zip_path, "rb") as f:
            for chunk in iter(lambda: f.read(65536), b""):
                sha256_hash.update(chunk)
        zip_sha = sha256_hash.hexdigest().lower()
        with open(ver_json, "r", encoding="utf-8") as f:
            v_out = json.load(f)
        v_out["sha256"] = zip_sha
        with open(ver_json, "w", encoding="utf-8") as f:
            json.dump(v_out, f, ensure_ascii=False, indent=2)
            f.write("\n")
        print(f"[OK] 已写入补丁包 SHA-256 至 version.json: {zip_sha}")
    except Exception as e:
        print(f"[!] 写入 version.json sha256 失败: {e}")

# 7. 清理暂存目录
try:
    shutil.rmtree(stage_dir)
except:
    pass

print("=" * 60)
print("  ★ 商业级发布构建圆满完成！★")
print(f"  成果物目录: {out_dir}")
print(f"  1. 发给新用户: {full_zip_name} (解压后双击即可永久使用)")
print(f"  2. 上传GitHub: {update_zip_name} (作为 Release 附件发布)")
print("=" * 60)
