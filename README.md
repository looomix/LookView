<div align="center">
  <img src="assets/app-icon.svg" width="128" height="128" alt="LookView Logo" />
</div>

<h1 align="center">LookView · 专业看图</h1>

<p align="center">
  <strong>干净、轻快、免费开源的 Windows 看图软件</strong><br/>
  无广告 · 无会员 · 无登录 · 不联网上传
</p>

<p align="center">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0-4F8DFF" alt="License: GPL-3.0" /></a>
  <img src="https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-22D3EE" alt="Platform: Windows 10/11 x64" />
  <img src="https://img.shields.io/badge/.NET%2010-Avalonia%20%2B%20SkiaSharp-8B5CF6" alt="Stack: .NET 10, Avalonia, SkiaSharp" />
  <img src="https://img.shields.io/badge/version-v0.3.1-2DD4BF" alt="Version: v0.3.1" />
</p>

**LookView（中文名：专业看图）** 基于 C# / .NET 10 + Avalonia + SkiaSharp 构建，内核精简、启动快。常看格式直接内置；RAW / PSD / JXL / EXR 等专业格式以**可选离线扩展包**提供，按需加载；并**原生支持直接查看 CAD 图纸（DWG / DXF）**，无需安装 AutoCAD。

> 当前版本：**v0.3.1** — 新增深色极光风格现代安装程序（流动线条进度条 + 轻量卸载程序），并完成全项目逻辑终审修复。

## 下载与安装

### 推荐：安装程序

运行 Release 中的 **`LookView-Setup-<版本>-win-x64.exe`**（Windows 10/11 x64，单文件自包含，**不需要安装 .NET 运行时，也不需要管理员权限**）：

- 双击即可安装：可选择安装位置（默认 `%LOCALAPPDATA%\Programs\LookView`）、是否创建桌面快捷方式、完成后是否启动 LookView。
- 安装界面为深色极光风格，带细线渐变 + 流动光带进度条与“准备 / 复制文件 / 写入集成 / 完成”四阶段指引。
- 安装时释放约 45 MB 的独立轻量卸载程序 `uninstall.exe`：双击它或从 Windows「设置 → 应用」卸载都会直接进入卸载界面。
- 卸载默认保留设置、缓存与日志（可在卸载界面勾选一并删除），关闭卸载窗口后自动清理安装目录；全程离线、不联网。
- 覆盖升级前请先关闭正在运行的 LookView；若选择了非空且并非 LookView 安装目录的文件夹，安装程序会拒绝写入，避免弄乱已有文件。
- 构建产物未做商业代码签名，首次运行安装程序或主程序时 Windows SmartScreen 可能提示「未知发布者」，选择「更多信息 → 仍要运行」即可；源码公开，可自行核对或重新构建。

### 免安装压缩包（便携使用）

从 Release 页面下载任一 zip，解压即用：

| 压缩包 | 说明 |
| --- | --- |
| `LookView-<版本>-win-x64.zip` | 完整包：主程序 + `extensions\Raster` + `extensions\Cad` + 示例图纸 |
| `LookView-<版本>-win-x64-core.zip` | 仅核心（约 17 MB 压缩包）：只含日常格式，最轻量 |
| `LookView-extensions-<版本>-win-x64.zip` | 仅扩展包：已有核心包时，解压覆盖到程序目录即可补齐专业格式与 CAD 支持 |

- **目录结构**：`LookView.exe`（单文件）、`extensions\Raster\LookView.Ext.Raster.exe`、`extensions\Cad\LookView.Ext.Cad.exe`。
- **可选安装**：删掉 `extensions` 目录就是纯核心版，随时解压扩展包即可恢复。
- **便携模式**：在程序目录新建空文件 `portable.flag`，设置与日志会写到程序目录下 `Data\`，不碰 `%LOCALAPPDATA%`。

## 核心亮点

- **纯净**：无广告、无弹窗、无 Pro/会员、无账号、无遥测；不发起任何网络请求。
- **轻盈**：内核只内置日常格式；TIFF / PSD / HEIC / RAW / CAD 等重解码器拆成独立可选的离线扩展包，按需加载、互不拖累，打开扩展格式时才启动对应宿主进程，空闲时零占用。
- **顺手**：深色无边框界面、自定义标题栏、可置顶；拖放打开文件/文件夹；同目录上一张/下一张（自然排序、可循环）；缩略预览预加载；EXIF/文件信息面板；缩放/平移/旋转/适应窗口/100%/全屏；移到回收站、重命名；记住上次设置与最近打开；单实例（再次打开文件会转发到已有窗口）；便携模式。
- **动图播放**：GIF / WebP 多帧动画自动播放，保留原图循环次数与帧延迟，支持暂停 / 继续 / 重播。
- **大图顺滑**：长边超过 4096px 的大图自动切换为分块（瓦片）加载，先出整图预览再按缩放级别补细节，100% 浏览不卡顿。
- **直接看 CAD 图纸**：`DWG` / `DXF` 打开即渲染，无需转图、无需 CAD 软件，深/浅底色自动适配；支持**模型空间 + 图纸布局**切换（`L` 键或工具栏「布局」），支持虚线 / 点划线等**线型图案**。
- **文件关联与右键菜单（可选）**：设置菜单 →「文件关联与右键菜单…」，一键把 LookView 登记为「打开方式」候选（图片 / 专业格式 / CAD 分组可选），并添加资源管理器右键「用 LookView 打开」；只写当前用户注册表（HKCU，无需管理员权限），可随时「全部移除」并恢复原有默认值。
- **一目了然的操作指引**：工具栏按钮旁自带快捷键小徽标（可在设置关闭）；`F1` 或 `?` 打开快捷键与操作帮助；起始页、错误页、需要扩展包页都直接给出下一步按钮（重试 / 在文件夹中显示 / 复制错误详情 / 下载扩展包）。
- **稳妥的文件操作**：移到回收站前确认（可记住不再询问）；重命名实时校验非法字符、自动补全扩展名、改扩展名二次确认；缩放预设菜单（25%–800%）、旋转保持当前视图；拖动不会把图片拖出视野；重复启动 / 文件关联只转发到已有窗口。
- **命令行渲染**：`LookView.exe --render <输入> <输出.bmp> [maxDim] [--bg #RRGGBB] [--layout <布局名>]`，可用于批处理、测试与扩展包验证。

## 支持的格式

| 类别 | 格式 | 提供方式 |
| --- | --- | --- |
| 内置核心 | JPG / JPEG / JPE / JFIF、PNG、BMP、GIF、WebP、ICO、SVG | 主程序内置（SkiaSharp / Svg.Skia） |
| 专业格式扩展包 `Raster` | TIFF、PSD / PSB、HEIC / HEIF、AVIF、JXL、EXR、HDR、TGA、DDS、QOI；相机 RAW：CR2 / CR3 / NEF / NRW / ARW / SRF / DNG / RAF / ORF / RW2 / PEF / SRW / RAW / 3FR / ERF / KDC / MRW / X3F | 离线扩展包（Magick.NET，首次释放图像取第 1 帧/页） |
| CAD 图纸扩展包 `Cad` | DWG（R13–2018 常见版本）、DXF | 离线扩展包（ACadSharp 解析 + SkiaSharp 栅格化） |

> 没有安装扩展包时打开对应文件，会给出清晰的「需要扩展包」提示，而不是报错或闪退。

## 快捷键与操作

| 操作 | 说明 |
| --- | --- |
| 鼠标滚轮 | 以光标位置为中心缩放 |
| 按住左键拖动 | 平移画面 |
| 双击画面 | 在「适应窗口」与「100%」之间切换 |
| `←` / `→` | 上一张 / 下一张 |
| `Home` / `End` | 第一张 / 最后一张 |
| `+` / `-`（含小键盘） | 放大 / 缩小 |
| `0` / 空格 | 适应窗口（空格在适应/100% 间切换） |
| `1` | 原始大小 100% |
| `R` | 顺时针旋转 90° |
| `L` | CAD 图纸：在模型空间与各图纸布局之间切换 |
| `I` | 显示/隐藏信息面板（含 EXIF） |
| `P` | 窗口置顶 |
| `F11` / `Esc` | 进入全屏 / 退出全屏 |
| `Delete` | 移到回收站 |
| `F2` | 重命名 |
| `Ctrl+O` | 打开文件 |
| `Ctrl+Shift+C` | 复制当前文件路径 |
| `Ctrl+,` | 打开全部设置 |
| 拖放 | 拖入图片/图纸文件或文件夹直接打开 |

「设置 ▾」菜单：排序方式（名称自然排序 / 修改时间 / 文件大小）、循环翻页、信息面板、窗口置顶、画布背景（棋盘格 / 深灰 / 纯黑 / 浅灰）、离线扩展包安装状态、打开扩展包目录/配置目录、关于与快捷键。

## CAD 图纸支持范围与限制

**已支持（模型空间 + 图纸布局，只读预览）**

- 文件：DWG（ACadSharp 支持 R13–2018 常见版本）、DXF（ASCII / 二进制）。
- 实体：`LINE`、`LWPOLYLINE`、`POLYLINE`（2D/3D）、`ARC`、`CIRCLE`、`ELLIPSE`、`SPLINE`、`POINT`、`SOLID`、`FACE3D`、`TEXT`、`MTEXT`、`HATCH`（填色）、`INSERT` 块参照（含动态块展开后的匿名块）、尺寸标注与引线（`LEADER`）等。
- 样式：图层与实体颜色（`ByLayer` / `ByBlock` / 真彩色 / ACI 索引色）、线宽、深色/浅色主题自适应底色、中文字体（微软雅黑 UI 回退）。
- 线型：`LTYPE` 线型图案（虚线、点划线等）按 DXF 定义的间隔绘制，支持实体线型与「随层」线型、线型比例（`LTSCALE` 按当前变换比例换算）。
- 布局：按 `L`（或工具栏「布局」按钮）在「模型空间 → 布局 1 → 布局 2 …」间循环；布局内绘制图框、标题栏、文字等图纸空间实体，`VIEWPORT` 视口绘制其边框。
- 输出：整图按最长边 3840px 栅格化后交给主程序显示/缩放，示例平面图约 0.6–1.6 秒完成。

**暂不支持（后续版本规划）**

- 不做 CAD 编辑、测距、图层开关、标注修改。
- 布局中的 `VIEWPORT` 视口只画边框，不会把模型空间内容按视口裁剪显示（布局需由绘图者把内容画在布局内或用图层控制）。
- 不解析外部参照（XREF）、光栅底图、OLE 对象。
- 不解析天正等第三方二次开发的自定义/代理对象（显示为空白或被忽略，属 CAD 生态的固有限制）。
- 含文字/图形符号的复杂线型（如 `GAS_LINE`）只按其中的线段段绘制，不渲染线型内嵌的文字或形状；文字样式与字距不会与 AutoCAD 像素级一致。
- 超大图纸（十万级实体）仍为一次性整图栅格化（输出最长边 3840px）；按视口增量重绘列入后续规划。

示例图纸：运行 `dotnet run --project tools\CadDemoGen -- samples` 可生成 `samples\demo-floorplan.dwg` 与 `samples\demo-floorplan.dxf`（同一张带中文标注的平面图，可直接双击体验；发布包内已附带）。

## 构建与开发

环境要求：Windows 10/11 x64、.NET SDK 10（NuGet 可访问即可，无需管理员权限；**本地单文件发布不需要 MSVC**）。

```powershell
# 一键：生成图标 -> 跑测试 -> 发布主程序 + 两个扩展宿主（自包含单文件）-> 打包 zip 与安装程序到 dist\
pwsh ./build.ps1

# 可选参数
pwsh ./build.ps1 -SkipTests      # 跳过测试
pwsh ./build.ps1 -NoExtensions   # 只发布轻量核心
pwsh ./build.ps1 -NoSetup        # 跳过安装程序（不内嵌完整包）
pwsh ./build.ps1 -Aot            # 主程序 NativeAOT 精简版（需要 MSVC C++ 生成工具；CI windows-latest 可直接用）
pwsh ./build.ps1 -Version 0.3.1  # 覆盖版本号

# 单独跑测试
dotnet test tests\LookView.Tests\LookView.Tests.csproj
```

CI：`.github/workflows/windows-release.yml` 在推送 `v*` 标签或手动触发时，于 `windows-latest` 上以 NativeAOT 发布主程序并生成 Release 附件。

### 源码结构

```
LookView/
├─ src/
│  ├─ LookView.Core/              版本、路径、设置、日志、文件导航（自然排序/过滤）、格式表与扩展包定义
│  ├─ LookView.Imaging/           Skia 解码（含 EXIF 方向、缩放解码）、SVG、EXIF、扩展宿主调度（ImageLoader / ExternalToolDecoder）
│  ├─ LookView.Extensions.Raster/ 扩展宿主：Magick.NET → PNG
│  ├─ LookView.Extensions.Cad/    扩展宿主：ACadSharp 读 DWG/DXF → 实体 → SkiaSharp 渲染 PNG（CadRenderer）
│  ├─ LookView.Setup/             现代安装/卸载程序（Avalonia 自绘极光进度条，内嵌完整包与轻量卸载程序，单文件自包含）
│  └─ LookView.App/               Avalonia 应用（无边框窗口、视口缩放/平移/旋转、目录导航、信息面板、设置、对话框）+ CLI
├─ tests/LookView.Tests/          xUnit 测试（导航、设置、格式路由、解码、EXIF、CAD 渲染、分块加载、动图、CAD 布局与线型、安装器规则、文件关联键位规范等 77 项）
├─ tools/CadDemoGen/              生成示例平面图 DWG/DXF
├─ tools/IconGen/                 由矢量源图生成多尺寸 app.ico / app.png
├─ assets/app-icon.svg            应用 LOGO 矢量源
├─ samples/                       示例图纸（本地生成，不入库）
├─ build.ps1                      发布与打包脚本
└─ .github/workflows/windows-release.yml
```

### 扩展包机制（可二次开发）

主程序与扩展包之间只有一条文本进程协议，不共享程序集、不注册 COM、不写注册表：

- 目录约定：`<exe目录>\extensions\<Pack>\LookView.Ext.<Pack>.exe`，其中 `<Pack>` 取 `Raster` 或 `Cad`。
- 调用约定：`LookView.Ext.<Pack>.exe --input <输入文件> --output <输出.png> --max-dim <最长边像素> [--theme dark] [--layout <CAD 布局名>]`；CAD 扩展另支持 `--list-layouts` 列出图纸布局。
- 返回约定：输出 PNG（首帧即可），标准输出一行 JSON `{"ok":true,"width":...,"height":...,"format":"..."}`，退出码 0；失败返回非 0 并在 stderr 说明。
- 主程序对扩展解出的图限制最长边（CAD 钳制到 3840px），避免大图撑爆内存。新增格式只需在 `LookView.Core/Models.cs` 的格式表登记扩展名与所属 Pack，并新增一个同协议宿主工程即可。

## 数据与隐私

- 设置与日志位置：`%LOCALAPPDATA%\LookView\`（`settings.json`、`logs\lookview.log`）；便携模式下为 `<程序目录>\Data\`。
- 不联网、不上传任何文件或统计信息；删除与重命名只作用于本机文件（删除进回收站，可撤销）。

## 更新记录

### v0.3.1

- **现代安装程序**：新增 `LookView-Setup-<版本>-win-x64.exe`（单文件自包含，内嵌完整包 zip 与独立轻量卸载程序）：深色极光渐变窗口 + 自绘细线流动进度条（青→蓝→紫渐变光带、彗星头光点、流动能量虚线、四阶段节点）；实时显示阶段、文件、字节与速度；安装位置可更改并校验（拒绝系统目录 / 非空无关目录），支持覆盖升级、桌面快捷方式、安装后启动、打开安装目录；写入开始菜单 / 桌面快捷方式与 HKCU 卸载登记（显示在 Windows「设置 → 应用」）；安装时释放独立轻量 `uninstall.exe`（约 45 MB），双击或从系统卸载均可，界面同风格（默认保留设置，可勾选一并删除），关闭后自动清理目录；检测 LookView 运行中并提示先关闭；全新安装失败/取消自动回滚半成品，支持随时取消与重试；完全离线、无需管理员权限。
- **逻辑终审修复**：分块大图各层级解码后统一对齐到精确尺寸并在越界时安全返回，修复极少数编解码器缩放偏差导致的边缘瓦片异常；CAD 布局切换增加重入保护（加载中/快速连按 L 不会并发查询或重复加载），取消或失败时恢复为实际显示的布局；切换文件时仅在加载成功后重置 CAD 布局状态，取消加载不再丢失当前图纸的布局；修复仅改变大小写的重命名（临时名两步改名，失败自动回滚）；窗口关闭时递增加载代次，避免后台回调触碰已关闭窗口；GIF/WebP 动图逐帧解码支持取消令牌；排序方式变化后错误页/缺扩展包页的导航序号同步刷新；旋转后「适应窗口」菜单百分比按旋转后的宽高计算。
- **打包与测试**：`build.ps1` 默认同时发布安装程序（`-NoSetup` 可跳过），Release 附件新增 `LookView-Setup-*.exe`；新增安装器规则单元测试（zip 顶层目录识别与 zip-slip 防护、安装目录安全校验、版本与路径约定）；单元测试共 77 项。

<details>
<summary><strong>v0.3.0</strong> — 稳定性、操作细节与设置中心（点击展开）</summary>

- **稳定性**：加载流程加取消令牌与异常兜底（加载中可按 Esc 取消，显示已用时间与格式提示）；重复请求自动作废旧解码 / 旧扩展宿主进程；超 2.5 亿像素图片直接拦截不解码；大图源超上限拒绝打开；分块瓦片失败两次即放弃、不再反复占位；动画循环次数语义修正（0=无限，N=播放 N 次）并在结束时提供「↻ 重播」；全局 UI 异常与未处理异常记录日志不再崩溃；单实例无参启动发激活指令，转发失败有提示。
- **文件操作**：删除前确认 + 400ms 去抖 + 重复进入保护（防误删多张）；重命名为严格的「文件名规则」（非法字符 / 保留设备名 / 结尾点与空格 / 超长 / 自动补扩展名 / 改扩展名确认）；删除成功提示「可在回收站还原」。
- **操作细节**：删除「实际大小」按钮改为点击缩放百分比弹出预设菜单（25%~800%）；旋转保持当前缩放与位置；拖动结束/失焦复位光标，平移带边界钳制；状态栏常驻显示旋转角度、CAD 布局、动图状态与大图细节比例；信息面板值可选中复制，并新增复制路径 / 定位文件按钮；加载中显示文件名、格式提示、已用秒数与取消按钮。
- **动图与信息**：动图新增「⏸ 暂停 / ▶ 继续 / ↻ 重播」按钮与空格键控制；信息面板额外显示加载方式、帧数、循环与总时长。
- **操作指引**：工具栏快捷键徽标（可关闭）；`F1` / `?` 快捷键与操作帮助窗口；错误页按原因分类（找不到 / 无权限 / 不支持 / 过大 / 损坏 / 超时 / 扩展包失败）并给出重试、在文件夹中显示、复制错误详情；需要扩展包页给出下载扩展包、打开扩展包目录、重试；起始页显示扩展包安装状态并可点击管理、最近打开支持单条定位 / 移除与清空；拖拽悬停显示「松开以打开」蒙层，多选 / 多文件拖放生成临时列表可左右翻页。
- **设置中心**：设置菜单重构为「全部设置… (Ctrl+,)」分组窗口（浏览 / 画布 / 扩展包与数据 / 系统集成 / 关于）与精简快捷菜单；新增删除前确认、快捷键徽标、窗口位置记忆、便携模式切换说明；文件关联与右键菜单入口显示已登记 / 未登记状态并可直达系统「默认应用」设置。
- **键盘与无障碍**：焦点在文本框时不拦截按键；焦点在按钮 / 菜单上时空格与回车保留原意；`P` 置顶、`Ctrl+,` 设置、`Ctrl+Shift+C` 复制路径、`Esc` 逐级退出（加载 / 错误页 / 全屏）。
- **测试与打包**：版本号统一升至 0.3.0；新增文件名规则、预加载策略、动图循环语义、超大像素拦截、分块细节比例等单元测试；`--render` 与 `--version` 可直接在终端输出。

</details>

<details>
<summary><strong>v0.2.1</strong> — 文件关联与右键菜单（点击展开）</summary>

- **文件关联与右键菜单**：设置菜单新增「文件关联与右键菜单…」对话框——按「内置图片 / 专业格式扩展包 / CAD 图纸」三组登记为 Windows「打开方式」候选（`HKCU\Software\Classes\LookView.*` + `OpenWithProgids` + `Applications\LookView.exe`），并按组备份 / 恢复原有的每用户默认值；另加资源管理器右键菜单「用 LookView 打开」。只写 HKCU、不需要管理员权限，支持一键「全部移除」。Windows 10/11 的默认程序由系统 UserChoice 决定，登记后如需设为默认请在「打开方式」里选择一次「始终使用」。
- 设置菜单在 Windows 上显示该入口；非 Windows 平台不显示。

</details>

<details>
<summary><strong>v0.2.0</strong> — 动图播放、大图分块与 CAD 布局/线型（点击展开）</summary>

- **GIF / WebP 动图播放**：逐帧解码、按原延迟与循环次数在画布内原地刷帧（不改窗口布局），超大动图限制 400 帧 / 160 MB 内存上限。
- **大图分块加载**：长边 > 4096px 的 JPG / PNG / BMP / WebP 自动启用瓦片加载（512px 瓦片、按缩放级别多级解码、LRU 缓存，先出整图预览再补细节）。
- **CAD 布局空间**：支持按名称读取并渲染图纸布局（图框 / 标题栏 / 文字），主程序可按 `L` 切换「模型空间 / 布局」。
- **CAD 线型**：虚线、点划线等 `LTYPE` 线型图案按比例渲染，支持随层线型。
- 示例图纸新增 CENTER / DASHED 轴线与图纸布局（Layout1）。

</details>

## 路线图（后续方向）

- 图片能力：复制到剪贴板、拖出另存、格式转换（另存为）、幻灯片播放。
- CAD：HATCH 图案填充、更多实体、布局视口裁剪、按视口增量重绘、超大图纸优化。
- 分发：MSIX 打包与代码签名（暂不做商业签名）、多语言界面。

## 依赖与致谢

[Avalonia](https://avaloniaui.net/) · [SkiaSharp](https://github.com/mono/SkiaSharp) · [Svg.Skia](https://github.com/wieslawsoltes/Svg.Skia) · [Magick.NET](https://github.com/dlemstra/Magick.NET) · [ACadSharp](https://github.com/DomCR/ACadSharp) · xUnit

## 许可证

[GPL-3.0](LICENSE)（GNU General Public License v3.0）。
