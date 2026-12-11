# ASS 取色器

给 Aegisub / ASS 字幕调色用的取色器。单文件网页，离线可用，直接输出 `&HBBGGRR` 格式的颜色代码。

**在线使用**：<https://bttlimit.github.io/ASSColorPicker/>

## 为什么单独做一个

Aegisub 自带的调色板要手算 BGR 顺序、还得反查十六进制；网页取色器大多只给 `#RRGGBB`，复制过去还得转一遍。这个工具吸完色直接给你 ASS 能用的 `HBBGGRR`，点一下就复制。

## 功能

- **吸管取色**：跨软件吸屏幕任意像素，取完自动复制（需要 Chrome / Edge 95+ 的 EyeDropper API）
- **颜色方块**：横轴饱和度、纵轴明度（HSV），右侧竖条是色相
- **HSV 数字**：点击输入或按住上下拖动；只改一个值时另外两个不变
- **ASS 栏**：`HBBGGRR`，BGR 顺序已自动转换，点一下复制
- **粘贴解析**：`#RRGGBB` / `&HBBGGRR` / `&HAABBGGRR` / `rgb(87,169,255)` / `87, 169, 255` 都能认

## 快捷键

| 按键 | 作用 |
| --- | --- |
| `S` | 启动吸管 |
| `C` | 复制 ASS 代码 |
| `Ctrl+V` | 粘贴色值 |

## 怎么用

有两种方式：

1. **直接开网页**：浏览器打开 `ASSColorPicker.html`（或上面的在线地址）。
2. **独立窗口**：双击 [Release](https://github.com/BTTLimit/ASSColorPicker/releases) 里的 `ASSColorPicker.exe`。它是个 62 KB 的启动器，用本机 Chrome / Edge 开一个独立窗口；找不到浏览器就退回默认浏览器。
   Win11 自带 Edge，直接可用。

设置存在 `%LOCALAPPDATA%\ASSColorPicker\profile`，删掉就恢复默认；删掉整个程序文件夹不影响系统。

## 仓库说明

- `ASSColorPicker.html` —— 工具本体，单文件、无外部依赖、无网络请求。
- `index.html` —— GitHub Pages 的重定向入口，指向本体。
- `ASSColorPicker.exe` —— 启动器，编译产物，没有源码，只放在 Release。

## 许可

[MIT](LICENSE)
