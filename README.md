# ASS 取色器

给 Aegisub / ASS 字幕调色用的屏幕取色器，吸完色直接给出 ASS 能用的 `HBBGGRR`。

## 功能

- 原生放大镜吸管：全屏压暗、放大圆跟随鼠标，取色后自动复制
- 直接输出 `HBBGGRR`（BGR 顺序），另有 `#RRGGBB`（HEX）复制栏，点一下即可复制
- HSV 色块 / 数字框 / 色相条联动，只改一个分量时另外两个不变
- 粘贴解析：`#RRGGBB`、`&HBBGGRR`、`#RGB`、`rgb(87,169,255)`、`87, 169, 255` 都认
- 和「头像工坊」联动：`--pick` 参数可从抠图工具里唤起吸管

## 安装

- **用现成的**：从 [Releases](https://github.com/BTTLimit/ASSColorPicker/releases) 下载便携包，解压双击 `ASSColorPicker.exe`（自带启动器，不写注册表）。
- **只用网页**：打开[在线版](https://bttlimit.github.io/ASSColorPicker/)，浏览器里也能用（吸管走 Chrome / Edge 的 EyeDropper）。
- **从源码构建**：`build.ps1` 用系统自带 `csc.exe` 编启动器，不需要装 SDK。

## 使用

- 双击 exe 打开取色器窗口，点「吸管取色」后到屏幕上点任意像素。
- 取到的颜色直接显示在 ASS 和 HEX 栏：点一下或按 `C` 复制 ASS，点 HEX 栏或按 `H` 复制 `#RRGGBB`；按 `S` 重新吸色；`Ctrl+V` 可粘贴色值反查。
- 设置存在 `%LOCALAPPDATA%\ASSColorPicker\profile`，删掉即恢复默认。

## 参与程度

| 环节 | 谁做的 |
| --- | --- |
| 需求、方向、验收 | 用户 |
| 代码实现、文档、调试 | AI（DeepSeek Harness 会话） |

页面、C# 启动器、放大镜都由 AI 编写；放大镜位置模型、与头像工坊的联动方式是你提出来的，AI 实现。

> 仓库的提交作者都是账号本人——AI 没有独立账号，所以参与程度只能这样说明，`git log` 里看不出来。

<details>
<summary>详细说明（原有内容）</summary>

给 Aegisub / ASS 字幕调色用的屏幕取色器，输出 `HBBGGRR`（BGR 顺序，不带 `&H` 前后缀）。

v1.9.6 起是一个便携小应用：**C# 启动器 + 本机控制通道 + 原生放大镜**，并和「头像工坊」做了完整联动（见下文）。

**在线使用（浏览器模式）**：<https://bttlimit.github.io/ASSColorPicker/>
浏览器模式只能用 Chrome / Edge 自带的 EyeDropper，放大镜位置不可调；要完整体验请下载 Release。

![原生放大镜](docs/magnifier.jpg)
![放大镜设置](docs/settings.png)

> 截图中的桌面、其他软件窗口、账号与头像已做打码处理。

## 功能

- **原生放大镜吸管**：全屏压暗，放大圆跟随鼠标；启动约 0.2 秒
- **位置可调**：圆心在鼠标的左上 / 右上 / 左下 / 右下，距离 24–600 px
- **自动换边**：放大镜超出屏幕时按越界的轴翻到屏幕内的一侧，可开关
- **颜色方块 / HSV 数字框 / 色相条**：只改一个分量时另外两个不变
- **ASS 栏**：实时显示 `HBBGGRR`，点一下复制；拖滑块松手自动复制
- **粘贴解析**：`#RRGGBB` / `&HBBGGRR` / `&HAABBGGRR` / `rgb(87,169,255)` / `87, 169, 255`
- **取色不挡视线**：自动隐藏「ASS 取色器」「头像工坊」和命令行，退出后恢复
- **120 秒自动取消**：不会一直压着屏幕
- **与「头像工坊」联动**：自动吸管、取消恢复、keep-app、Esc 一键关闭

## 快速开始

1. 到 [Releases](https://github.com/BTTLimit/ASSColorPicker/releases) 下载 `ASSColorPicker-v1.9.7.zip` 并解压。
2. 双击 `ASSColorPicker.exe`。

首次运行 Windows 可能提示「未知发布者」（未签名程序），点“运行”即可。

文件：

| 文件 | 说明 |
| --- | --- |
| `ASSColorPicker.exe` | 启动器（本机控制通道 + 设置读写 + 一键关闭） |
| `ASSColorPicker.html` | 工具本体，也可以直接用浏览器打开（此时吸管退回浏览器自带） |
| `MagnifierPicker.exe` | 原生放大镜（C#） |
| `MagnifierPicker.ps1` | PowerShell 版放大镜（备用） |
| `magnifier.ini` | 方向 / 距离 / 自动换边 / 倍数 / 半径 |
| `放大镜吸管.bat` | 单独启动放大镜 |

## 与「头像工坊」的联动

两个软件是独立程序，通过 **本机回环 HTTP + 剪贴板 + 一个状态文件** 协作，不写注册表。

### 1. 从头像工坊启动

头像工坊点「取色器吸色」时执行：

```text
ASSColorPicker.exe --pick            # 勾选“取色时隐藏本窗口和命令行”（默认）
ASSColorPicker.exe --pick --keep-app # 未勾选，保留头像工坊本体
```

启动器随后：

- **没有实例**：在 `127.0.0.1:47823` 起服务，打开 `http://127.0.0.1:47823/?pick=1`。页面加载 350ms 后自动调用吸管，不用再点一次。
- **已有实例**：`POST /api/request-pick[?keepApp=1]`，页面每 1.2 秒轮询 `/api/poll-pick`，取到请求就自动开吸管。
  是否“已有页面”按 **取色器窗口是否存在** 判断（不是按请求时间），避免端口上残留的无窗口服务把请求吃掉。

### 2. keep-app：不隐藏头像工坊

- 取消勾选「取色时隐藏本窗口和命令行」时，启动器把 `--keep-app` 传给放大镜；
- 放大镜只隐藏「ASS 取色器」，**保留头像工坊**（也在截图里），所以可以直接吸头像工坊预览窗口里的颜色；
- 勾选时按默认隐藏头像工坊、命令行和取色器。

### 3. 取色结果

放大镜左键取色后：

1. 把 `HBBGGRR` 写入剪贴板；
2. 头像工坊常驻监听剪贴板，读到颜色就套到底色并实时预览；
3. 同时把本次取色状态写入 `%LOCALAPPDATA%\ASSColorPicker\pick-state.json`。

### 4. 取消也要恢复

状态文件格式：

```json
{"picking": true,  "seq": 3, "t": 639326656405057075}
{"picking": false, "seq": 3, "result": "canceled", "t": 639326656405057999}
```

头像工坊点吸色后每 400ms 读一次：`t` 变化且 `picking=false` 就恢复窗口并置顶。
所以 **Esc / 右键取消** 也会把头像工坊弹回来，不用等 90 秒超时。

### 5. Esc 一键关闭

- 取色器窗口按 Esc（没开「关于 / 放大镜」弹窗）→ `POST /api/close-all`；
- 启动器向标题含 `ASS 取色器` / `Aegisub 颜色代码` 和 `头像工坊`（兼容旧名 `抠头像`）的窗口发 `WM_CLOSE`；
- 头像工坊任意位置按 Esc → 关自己，并调用 `close_color_picker()` 把取色器一起关掉。

### 6. 端口、token 与标题约定

- 只监听 `127.0.0.1`，首选 **47823**，占用则 47824…47842；
- 页面由启动器提供并注入一次性 token；`/api/settings` 需要 `X-Token`；
- 取色器窗口标题：`ASS 取色器 · Aegisub 颜色代码`；
- 头像工坊窗口标题：`头像工坊 vX · 背景调色 + 预览`（旧名 `抠头像` 也兼容）。

### 7. 数据位置

| 路径 | 内容 |
| --- | --- |
| `%LOCALAPPDATA%\ASSColorPicker\profile` | 浏览器设置 |
| `%LOCALAPPDATA%\ASSColorPicker\launcher.log` | 启动器日志 |
| `%LOCALAPPDATA%\ASSColorPicker\pick-state.json` | 取色状态（头像工坊读取） |

## 操作

| 操作 | 作用 |
| --- | --- |
| 左键 | 取当前鼠标处颜色，复制 ASS 代码，退出 |
| 右键 / Esc | 取消 |
| ↑ / ↓ | 圆心到鼠标的距离 ±8 |
| ← / → | 切换方向 |
| `+` / `-` | 放大倍数 |
| `S` | 启动吸管 |
| `C` | 复制 ASS 代码 |
| `H` | 复制 HEX 颜色（`#RRGGBB`） |
| `Ctrl+V` | 粘贴色值 |

120 秒无操作自动取消。设置写在 `magnifier.ini`，改完下次生效。

## 构建

需要 .NET Framework 4.x 自带的 `csc.exe`（Windows 10/11 默认就有）。

```powershell
.\build.ps1
```

产物在 `dist/`，并生成 `ASSColorPicker-v1.9.7.zip`。

手动编译：

```powershell
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /target:winexe /platform:anycpu /optimize+ /out:dist\ASSColorPicker.exe src\Launcher.cs
& $csc /target:winexe /platform:anycpu /optimize+ /r:System.Drawing.dll /r:System.Windows.Forms.dll /out:dist\MagnifierPicker.exe src\Magnifier.cs
```

仓库结构：

```text
ASSColorPicker.html      工具本体（单文件，可浏览器直接打开）
index.html               GitHub Pages 重定向入口
src/Launcher.cs          启动器：HTTP 通道、设置、取色流程、一键关闭
src/Magnifier.cs         原生放大镜：遮罩、放大圆、键盘钩子、keep-app
MagnifierPicker.ps1      PowerShell 备用放大镜
magnifier.ini            放大镜设置
build.ps1                构建脚本
docs/                    README 截图
```

## 版本

- **v1.9.7** 新增 HEX 复制栏：显示 `#RRGGBB`，点击 HEX 栏或按 `H` 复制
- **v1.9.6** 修复残留服务占端口导致点了吸色不出窗口；在线判断改为看取色器窗口是否存在
- v1.9.5 修复探测响应分批到达时误判、重复开 47824 窗口
- v1.9.4 头像工坊取消“隐藏本窗口”时 keep-app 只藏取色器
- v1.9.3 适配改名为「头像工坊」后的窗口标题
- v1.9.2 修复放大镜鼠标点状拖影
- v1.9.1 修复第二次吸色 Esc 失效（全局键盘钩子）
- v1.9.0 原生 C# 放大镜、自动吸色、取消恢复、一键关闭
- v1.8 放大镜方向 / 距离 / 自动换边
- v1.7 吸管按钮直接调用原生放大镜
- v1.4–v1.6 单文件网页版、放大镜吸管

## 许可

MIT，见 [LICENSE](LICENSE)。

</details>
