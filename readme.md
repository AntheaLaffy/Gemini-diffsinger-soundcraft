# Gemini DiffSinger Soundcraft

基于 [OpenUtau](https://www.google.com/search?q=https%3A%2F%2Fgithub.com%2Fstakira%2FOpenUtau) 深度集成无头命令行工具 **`openutau-cli`** 的云端扒谱、调教与 DiffSinger 声库渲染工作流仓库，专为 **Gemini 云端 Linux 沙盒**（非 root 环境）一键构建与协作而设计。

## 核心能力一览

| 模块 | 关键命令 | 适用场景 |
| :--- | :--- | :--- |
| **人声自动扒谱** | `analyze transcribe --engine game\|some` | 将人声干声直接转录为 `.ustx` 或 `.mid` 初稿，支持指定 BPM、语种与分段阈值 |
| **音高提取与 PITD 直灌** | `analyze f0` / `analyze pitch-to-part` | 调用 **RMVPE** / CREPE 提取原唱 F0，并将音高曲线直接写入目标人声轨的 `PITD` |
| **音频预处理** | `analyze hnsep` / `analyze slice` | 谐波与噪声分离（`hnsep_240512`）、静音自动切片 |
| **多格式无损互转** | `convert` | 支持 `.ustx`、`.ust`、`.mid`、`.svp`、`.vsqx`、`.ufdata`、`.musicxml`、`.vvproj`、`.ds` 互转与多轨合并 |
| **工程编辑与校验** | `project` / `track` / `part` / `note` / `batch` | 批量写入音符（`--from-json`）、33 项内置批处理、DiffSinger 推荐表情同步与工程完整性校验 |
| **无头渲染与分轨导出** | `render` | 输出立体声混音或 `--stems` 分轨单声道 WAV，支持按小节区间渲染与 `--onnx-runner cpu` |

## 预发布模型资产（GitHub Releases）

本仓库 Releases 已托管预打包的 DiffSinger 声库模型，云端构建时可直接拉取安装：

| Release Tag | 文件名 | 大小 | 说明 |
| :--- | :--- | :--- | :--- |
| [v0.00](https://www.google.com/search?q=https%3A%2F%2Fgithub.com%2FAntheaLaffy%2FGemini-diffsinger-soundcraft%2Freleases%2Ftag%2Fv0.00) | `Aikie_ML_v251a.zip` | ~519 MiB | **Aikie（秋绘）多语言 DiffSinger 声库** |

直链地址：

```text
https://github.com/AntheaLaffy/Gemini-diffsinger-soundcraft/releases/download/v0.00/Aikie_ML_v251a.zip
```

## 在 Gemini 云端沙盒中一键构建

Gemini 云端沙盒为 **Linux x64 非 root 容器**，系统默认未预装 `.NET 10` SDK，且仓库内排除了 14 个体积较大的内置 G2P 字典压缩包（`OpenUtau.Core/G2p/Data/g2p-*.zip`）。按以下流程即可在约 1–2 分钟内完成全套构建、分析模型安装与 Release 声库部署。

### 方式一：直接让 Gemini 执行的提示词模板

在新的 Gemini 对话中发送仓库链接，并附带下面这段指令即可自动完成部署：

> 请帮我拉取 `https://github.com/AntheaLaffy/Gemini-diffsinger-soundcraft`，按仓库 `README.md` 中的 Gemini 云端构建步骤安装 `.NET 10` 到 `$HOME/.dotnet`、补齐 14 个 `g2p-*.zip` 字典包并编译 `openutau-cli`，再安装 `rmvpe`、`game` 分析包以及 Release `v0.00` 中的声库 `Aikie_ML_v251a.zip`，最后验证 `openutau-cli singer list`。

### 方式二：分步构建命令（Linux x64 / 非 root）

#### 1. 安装 `.NET 10` SDK 到用户目录

无需 `sudo`，直接安装至 `$HOME/.dotnet`：

```bash
set -e
curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
chmod +x /tmp/dotnet-install.sh
/tmp/dotnet-install.sh --channel 10.0 --install-dir "$HOME/.dotnet"

export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$DOTNET_ROOT:$PATH"
dotnet --version
```

#### 2. 拉取本仓库并补齐内置 G2P 字典包

`OpenUtau.Core/G2p/Data/Resources.resx` 在编译时会嵌入 14 个 `g2p-*.zip` 资源文件。由于源码打包规则排除了 `.zip`，编译前需从上游 OpenUtau 补齐：

```bash
git clone --depth 1 https://github.com/AntheaLaffy/Gemini-diffsinger-soundcraft.git "$HOME/soundcraft"
cd "$HOME/soundcraft"

G2P_DIR="OpenUtau.Core/G2p/Data"
G2P_BASE="https://raw.githubusercontent.com/stakira/OpenUtau/master/OpenUtau.Core/G2p/Data"

for f in \
  g2p-arpabet.zip g2p-de.zip g2p-de-marzipan.zip g2p-es.zip \
  g2p-fil.zip g2p-fr.zip g2p-fr-millefeuille.zip g2p-it.zip \
  g2p-ja-mono.zip g2p-ko.zip g2p-pt.zip g2p-ru.zip \
  g2p-uk.zip g2p-arpabet-plus.zip; do
  [ -f "$G2P_DIR/$f" ] || curl -fsSL "$G2P_BASE/$f" -o "$G2P_DIR/$f"
done
```

#### 3. 编译 `openutau-cli`

```bash
cd "$HOME/soundcraft"
dotnet build OpenUtau.Cli/OpenUtau.Cli.csproj -c Release

# 建议建立便捷入口
CLI="$HOME/soundcraft/OpenUtau.Cli/bin/Release/net10.0/openutau-cli"
"$CLI" --version
"$CLI" tool list
```

#### 4. 安装扒谱与音高分析扩展包

```bash
# 核心扒谱与音高提取包
"$CLI" package install rmvpe
"$CLI" package install game

# 可选：谐波/噪声分离 与 DiffSinger 社区通用声码器
"$CLI" package install hnsep_240512
"$CLI" package install pc_nsf_hifigan_44.1k_hop512_128bin_2025.02

"$CLI" package list
```

#### 5. 下载并安装 Release 声库模型（`v0.00`）

安装 DiffSinger 声库时建议显式指定 `--type diffsinger` 以及 UTF-8 编码，避免默认按 Classic UTAU / Shift-JIS 解析：

```bash
mkdir -p "$HOME/soundcraft_models"
curl -fsSL \
  "https://github.com/AntheaLaffy/Gemini-diffsinger-soundcraft/releases/download/v0.00/Aikie_ML_v251a.zip" \
  -o "$HOME/soundcraft_models/Aikie_ML_v251a.zip"

"$CLI" singer install \
  --type diffsinger \
  --archive-encoding utf-8 \
  --text-encoding utf-8 \
  "$HOME/soundcraft_models/Aikie_ML_v251a.zip"

# 验证声库是否就绪
"$CLI" singer list
```

> 如果希望将模型与数据目录和默认 `~/.local/share/OpenUtau` 隔离，可在任意命令中追加全局参数 `--data-dir <dir>`、`--cache-dir <dir>` 或 `--singer-dir <dir>`。

## 常用扒谱与渲染工作流示例

以下命令假设已设置 `CLI="$HOME/soundcraft/OpenUtau.Cli/bin/Release/net10.0/openutau-cli"`。

### 1. 用 GAME 从干声生成扒谱初稿

```bash
"$CLI" analyze transcribe vocals.wav \
  --engine game \
  --bpm 130 \
  --lang ja \
  -o draft.ustx
```

### 2. 用 RMVPE 提取音高并直灌到人声轨 `PITD`

```bash
# 仅导出 F0 曲线（CSV / JSON）
"$CLI" analyze f0 vocals.wav --method rmvpe -o f0.csv

# 将工程内伴奏/干声轨（wave-part）的 RMVPE 音高写入目标人声轨（voice-part）的 PITD 曲线
"$CLI" analyze pitch-to-part draft.ustx \
  --wave-part 0 \
  --voice-part 1 \
  -o draft_with_pitd.ustx
```

### 3. 配置 DiffSinger 声库、同步推荐表情并校验工程

```bash
"$CLI" track set draft.ustx 0 \
  --singer "<singer_name>" \
  --phonemizer "DiffSingerJapanesePhonemizer" \
  --renderer DIFFSINGER \
  -i

"$CLI" project expressions draft.ustx --sync-suggested -i
"$CLI" project validate draft.ustx --json
```

### 4. 格式转换与 DiffSinger 脚本导出

```bash
# 导出 MIDI 供宿主 DAW / 听辨核对
"$CLI" convert draft.ustx -o draft.mid

# 导出 DiffSinger .ds 脚本（含音高与方差预测）
"$CLI" convert draft.ustx --to ds --export-pitch true --export-variance -o part.ds
```

### 5. 云端无头渲染（CPU 模式与分轨导出）

Gemini 云端沙盒通常为纯 CPU 环境，渲染时建议显式指定 `--onnx-runner cpu`；支持按小节切片渲染以快速做 A/B 听感核对：

```bash
# 预检渲染计划（不写盘）
"$CLI" render draft.ustx --dry-run --json

# 渲染整曲混音
"$CLI" render draft.ustx --onnx-runner cpu -o mix.wav

# 仅渲染第 8–16 小节的分轨干声（0-based）
"$CLI" render draft.ustx --stems --start-bar 8 --end-bar 16 --onnx-runner cpu -o stems/track.wav
```

## 仓库结构速览

| 目录 / 文件 | 说明 |
| :--- | :--- |
| `OpenUtau.Cli/` | 跨平台无头命令行工具 `openutau-cli` 源码与[命令参考文档](https://www.google.com/search?q=OpenUtau.Cli%2FREADME.md) |
| `OpenUtau.Core/` | 核心音频分析（GAME、SOME、RMVPE、CREPE、HN-SEP）、格式读写、DiffSinger 与渲染引擎 |
| `OpenUtau.Plugin.Builtin/` | 内置多语言音素器集合 |
| `runtimes/` | 预编译原生库（含 `linux-x64/native/libworldline.so` 等） |
| `pack-source.sh` | 本地轻量源码打包脚本（排除构建产物与 `.zip`，便于快速上传） |

## 常见问题排查

- **编译报错 `MSB3103: Could not find file '.../G2p/Data/g2p-arpabet.zip'`**
  说明尚未执行第 2 步补齐 14 个 `g2p-*.zip` 字典包。补齐后重新运行 `dotnet build OpenUtau.Cli/OpenUtau.Cli.csproj -c Release` 即可。
- **沙盒内 `dotnet` 找不到**
  每次新开 shell 时需确保已导出 `export DOTNET_ROOT="$HOME/.dotnet"` 与 `export PATH="$DOTNET_ROOT:$PATH"`。
- **云端环境无 GPU 导致推理报错**
  在 `render` 命令中加上 `--onnx-runner cpu`，必要时用 `--threads` 控制并发线程数。
- **多和声与跨音色段落的扒谱精度**
  自动化模型（GAME / SOME / RMVPE）适合单声部主唱起稿与 `PITD` 参考；遇到多和声伴唱、八度跳变或音色分轨时，建议导出分轨 WAV 后配合人耳听辨与左右声道 A/B 对照进行人工精修。

## 开源协议

本项目沿用上游 OpenUtau 的 [MIT License](https://www.google.com/search?q=LICENSE.txt)。预发布声库模型与第三方分析扩展包请遵守各自原发布者的使用条款与授权协议。
