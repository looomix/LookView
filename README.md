# LookView · 专业看图

**一款干净、轻快、免费开源的 Windows 看图软件（中文名：专业看图）**：无广告、无会员、无登录、不联网上传。
基于 C# / .NET 10 + Avalonia + SkiaSharp 构建，内核精简、启动快；专业格式（RAW / PSD / JXL / EXR…）以**可选离线扩展包**的形式提供，并**原生支持直接查看 CAD 图纸（DWG / DXF）**，不需要安装 AutoCAD。

> 当前版本：**v0.2.1**（动图播放 · 大图分块 · CAD 布局与线型 · 文件关联与右键菜单）

---

## 特性

- **纯净**：无广告、无弹窗、无 Pro/会员、无账号、无遥测；不发起任何网络请求。
- **轻盈**：内核只内置日常格式；TIFF / PSD / HEIC / RAW / CAD 等重解码器拆成独立可选的离线扩展包，按需加载、互不拖累，打开扩展格式时才启动对应宿主进程，空闲时零占用。
- **顺手**：深色无边框界面、自定义标题栏、可置顶；拖放打开文件/文件夹；同目录上一张/下一张（自然排序、可循环）；缩略预览预加载；EXIF/文件信息面板；缩放/平移/旋转/适应窗口/100%/全屏；移到回收站、重命名；记住上次设置与最近打开；单实例（再次打开文件会转发到已有窗口）；便携模式。
- **动图播放**：GIF / WebP 多帧动画自动播放，保留原图循环次数与帧延迟。
- **大图顺滑**：长边超过 4096px 的大图自动切换为分块（瓦片）加载，先出整图预览再按缩放级别补细节，100% 浏览不卡顿。
- **直接看 CAD 图纸**：`DWG` / `DXF` 打开即渲染，无需转图、无需 CAD 软件，深/浅底色自动适配；支持**模型空间 + 图纸布局**切换（`L` 键或工具栏「布局」），支持虚线 / 点划线等**线型图案**。
- **文件关联与右键菜单（可选）**：设置菜单 →「文件关联与右键菜单…」，一键把 LookView 登记为「打开方式」候选（图片 / 专业格式 / CAD 分组可选），并添加资源管理器右键「用 LookView 打开」；只写当前用户注册表（HKCU，无需管理员权限），可随时「全部移除」并恢复原有默认值。
- **命令行渲染**：`LookView.exe --render <输入> <输出.bmp> [maxDim] [--bg #RRGGBB] [--layout <布局名>]`，可用于批处理、测试与扩展包验证。

## 支持的格式

| 类别 | 格式 | 提供方式 |
| --- | --- | --- |
| 内置核心 | JPG / JPEG / JPE / JFIF、PNG、BMP、GIF、WebP、ICO、SVG | 主程序内置（SkiaSharp / Svg.Skia） |
| 专业格式扩展包 `Raster` | TIFF、PSD / PSB、HEIC / HEIF、AVIF、JXL、EXR、HDR、TGA、DDS、QOI；相机 RAW：CR2 / CR3 / NEF / NRW / ARW / SRF / DNG / RAF / ORF / RW2 / PEF / SRW / RAW / 3FR / ERF / KDC / MRW / X3F | 离线扩展包（Magick.NET，首次释放图像取第 1 帧/页） |
| CAD 图纸扩展包 `Cad` | DWG（R13–2018 常见版本）、DXF | 离线扩展包（ACadSharp 解析 + SkiaSharp 栅格化） |

> 没有安装扩展包时打开对应文件，会给出清晰的「需要扩展包」提示，而不是报错或闪退。

## 下载与安装

从 Release 页面下载任一压缩包，解压即用（Windows 10/11 x64，自包含，**不需要安装 .NET 运行时**）：

| 压缩包 | 说明 |
| --- | --- |
| `LookView-<版本>-win-x64.zip` | 完整包：主程序 + `extensions\Raster` + `extensions\Cad` + 示例图纸 |
| `LookView-<版本>-win-x64-core.zip` | 仅核心（约 17 MB 压缩包）：只含日常格式，最轻量 |
| `LookView-extensions-<版本>-win-x64.zip` | 仅扩展包：已有核心包时，解压覆盖到程序目录即可补齐专业格式与 CAD 支持 |

- **目录结构**：`LookView.exe`（单文件）、`extensions\Raster\LookView.Ext.Raster.exe`、`extensions\Cad\LookView.Ext.Cad.exe`。
- **可选安装**：删掉 `extensions` 目录就是纯核心版，随时解压扩展包即可恢复。
- **便携模式**：在程序目录新建空文件 `portable.flag`，设置与日志会写到程序目录下 `Data\`，不碰 `%LOCALAPPDATA%`。
- 构建产物未做商业代码签名，首次运行 Windows SmartScreen 可能提示「未知发布者」，选择「更多信息 → 仍要运行」即可；源码公开可自行核对或重新构建。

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
| 拖放 | 拖入图片/图纸文件或文件夹直接打开 |

「设置 ▾」菜单：排序方式（名称自然排序 / 修改时间 / 文件大小）、循环翻页、信息面板、窗口置顶、画布背景（棋盘格 / 深灰 / 纯黑 / 浅灰）、离线扩展包安装状态、打开扩展包目录/配置目录、关于与快捷键。

## CAD 图纸支持范围与限制

这是最受关注的能力，这里如实说明边界，避免误解：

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

## 构建

环境要求：Windows 10/11 x64、.NET SDK 10（NuGet 可访问即可，无需管理员权限；**本地单文件发布不需要 MSVC**）。

```powershell
# 一键：生成图标 -> 跑测试 -> 发布主程序 + 两个扩展宿主（自包含单文件）-> 打包 zip 到 dist\
pwsh ./build.ps1

# 可选参数
pwsh ./build.ps1 -SkipTests      # 跳过测试
pwsh ./build.ps1 -NoExtensions   # 只发布轻量核心
pwsh ./build.ps1 -Aot            # 主程序 NativeAOT 精简版（需要 MSVC C++ 生成工具；CI windows-latest 可直接用）
pwsh ./build.ps1 -Version 0.2.0  # 覆盖版本号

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
│  └─ LookView.App/               Avalonia 应用（无边框窗口、视口缩放/平移/旋转、目录导航、信息面板、设置、对话框）+ CLI
├─ tests/LookView.Tests/          xUnit 测试（导航、设置、格式路由、解码、EXIF、CAD 渲染、分块加载、动图、CAD 布局与线型、文件关联键位规范等 35 项）
├─ tools/CadDemoGen/               生成示例平面图 DWG/DXF
├─ tools/IconGen/                  由矢量源图生成多尺寸 app.ico / app.png
├─ assets/app-icon.svg             应用图标矢量源
├─ samples/                        示例图纸（本地生成，不入库）
├─ build.ps1                       发布与打包脚本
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

### v0.2.1

- **文件关联与右键菜单**：设置菜单新增「文件关联与右键菜单…」对话框——按「内置图片 / 专业格式扩展包 / CAD 图纸」三组登记为 Windows「打开方式」候选（`HKCU\Software\Classes\LookView.*` + `OpenWithProgids` + `Applications\LookView.exe`），并按组备份 / 恢复原有的每用户默认值；另加资源管理器右键菜单「用 LookView 打开」。只写 HKCU、不需要管理员权限，支持一键「全部移除」。Windows 10/11 的默认程序由系统 UserChoice 决定，登记后如需设为默认请在「打开方式」里选择一次「始终使用」。
- 设置菜单在 Windows 上显示该入口；非 Windows 平台不显示。

### v0.2.0

- **GIF / WebP 动图播放**：逐帧解码、按原延迟与循环次数在画布内原地刷帧（不改窗口布局），超大动图限制 400 帧 / 160 MB 内存上限。
- **大图分块加载**：长边 > 4096px 的 JPG / PNG / BMP / WebP 自动启用瓦片加载（512px 瓦片、按缩放级别多级解码、LRU 缓存，先出整图预览再补细节）。
- **CAD 布局空间**：支持按名称读取并渲染图纸布局（图框 / 标题栏 / 文字），主程序可按 `L` 切换「模型空间 / 布局」。
- **CAD 线型**：虚线、点划线等 `LTYPE` 线型图案按比例渲染，支持随层线型。
- 示例图纸新增 CENTER / DASHED 轴线与图纸布局（Layout1）。

## 路线图（后续方向）

- 图片能力：复制到剪贴板、拖出另存、格式转换（另存为）、幻灯片播放。
- CAD：HATCH 图案填充、更多实体、布局视口裁剪、按视口增量重绘、超大图纸优化。
- 分发：MSIX 安装包（暂不做商业签名）、多语言界面。

## 依赖与致谢

[Avalonia](https://avaloniaui.net/) · [SkiaSharp](https://github.com/mono/SkiaSharp) · [Svg.Skia](https://github.com/wieslawsoltes/Svg.Skia) · [Magick.NET](https://github.com/dlemstra/Magick.NET) · [ACadSharp](https://github.com/DomCR/ACadSharp) · xUnit

## 许可证

[GPL-3.0](LICENSE)（GNU General Public License v3.0）。
