# KeepAwake

一个极简的 Windows 保持唤醒小工具：常驻系统托盘，阻止系统因空闲而自动睡眠。

- 单个约 19 KB 的 exe，无需安装、无依赖（使用系统自带的 .NET Framework 4.x）
- 不改注册表、不改电源计划；进程退出或被杀后防休眠锁自动释放
- 同一时间只运行一个托盘实例

## 功能

- **托盘图标**：橙色咖啡杯（带蒸汽）= 正在保持唤醒；灰色咖啡杯 = 已关闭
- **左键单击图标**：切换开 / 关
- **右键菜单**：
  - 保持唤醒
  - 同时保持屏幕常亮（默认只保系统不睡，屏幕仍可自动关闭）
  - 定时关闭：30 分钟 / 1 小时 / 2 小时 / 4 小时 / 8 小时 / 不定时；开启后菜单与提示会显示剩余时间，到点自动关闭并弹出气泡提示
  - 退出

## 下载

从 [Releases](../../releases) 下载 `KeepAwake.exe`。

系统要求：Windows 8 及以上（Windows 10 / 11 均可），x64 或 x86。

## 使用

### 托盘模式

直接运行 `KeepAwake.exe`，默认开启保持唤醒。也可以带参数启动：

```text
KeepAwake.exe --for 2h --screen
```

### 命令行参数

| 参数 | 说明 |
| --- | --- |
| `--for <时长>` | 定时自动关闭。省略单位 = 分钟；支持 `s` 秒、`m` 分、`h` 时、`d` 天，可组合，如 `90`、`45m`、`2h`、`1h30m`、`3600s` |
| `--screen` | 同时保持屏幕常亮（别名 `--display`） |
| `--headless` | 不显示托盘图标，只在后台持锁，适合被脚本或计划任务调用；配合 `--for` 使用，进程结束时锁自动释放（别名 `--no-tray`） |
| `--help` | 弹出用法说明 |

`--for` 也可以和托盘模式一起用，例如 `KeepAwake.exe --for 90m` 会打开托盘并开始倒计时。

无参数时是托盘模式；`--headless` 时没有托盘图标，可以用任务管理器或 `taskkill` 结束。

### 命令行示例

```bat
:: 后台保持 2 小时不睡眠，同时保持屏幕常亮
KeepAwake.exe --headless --for 2h --screen

:: 在计划任务里使用：任务开始后一直保持唤醒，直到任务脚本结束时 taskkill 掉它
KeepAwake.exe --headless
```

想要开机自启托盘，把 `KeepAwake.exe` 的快捷方式放进 `shell:startup` 即可，工具本身不写自启动项。

## 工作原理

开启保持唤醒时，工具调用 Windows 电源管理 API：

1. `PowerCreateRequest` 创建一个带原因字符串的电源请求句柄；
2. `PowerSetRequest(h, PowerRequestSystemRequired)` 阻止系统因空闲睡眠；
3. 勾选屏幕常亮时，再调用 `PowerSetRequest(h, PowerRequestDisplayRequired)`（关闭时 `PowerClearRequest`）；
4. 关闭或进程退出时 `PowerClearRequest` + `CloseHandle`；即使进程崩溃或被强制结束，内核也会在句柄关闭时自动释放请求。

如果 `PowerCreateRequest` 不可用，则回退到专用线程循环调用 `SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED [| ES_DISPLAY_REQUIRED])`。

原因字符串为 `KeepAwake: keeping the computer awake`。在管理员终端运行 `powercfg /requests`，可以看到 `KeepAwake.exe` 及这条原因。

## 边界

这个工具只阻止**因空闲超时**触发的自动睡眠 / 休眠，不会阻止：

- 合盖（默认动作仍是睡眠，除非在电源选项里改为“不采取任何操作”）
- 按电源键、开始菜单里的“睡眠”
- 电量严重不足时的自动睡眠 / 关机
- Windows 更新重启

需要屏幕常亮时请显式勾选或传 `--screen`；默认只保证系统不进入空闲睡眠。

如果需要阻止合盖睡眠，请在“控制面板 → 电源选项 → 选择关闭盖子的功能”中自行调整（Power 按钮同理）。

## 自行编译

无需安装编译器或 SDK，使用系统自带的 .NET Framework 4.x 编译器：

```bat
build.cmd
```

会在当前目录生成 `KeepAwake.exe`。等价的命令：

```bat
%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /optimize+ /codepage:65001 ^
  /out:KeepAwake.exe /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll KeepAwake.cs
```

32 位系统请把 `Framework64` 换成 `Framework`。

## 文件

- `KeepAwake.cs` — 全部源码（WinForms 托盘 + 命令行）
- `build.cmd` — 编译脚本
- `KeepAwake.exe` — 编译产物（通过 Release 发布）

## License

[MIT](LICENSE)
