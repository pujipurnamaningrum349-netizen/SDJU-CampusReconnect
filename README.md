# 上海电机学院 · 校园网自动重连（SDJU-CampusReconnect）

> **⚠️ 上海电机学院（SDJU）专用工具**：本软件仅适用于**上海电机学院校园有线网络**（认证地址 `http://10.100.10.130/`，校园网网关 `172.29.255.254`），基于本校 Dr.COM 桌面端认证接口实现。**不适用于其他高校或非本校网络环境**，在非本校有线网下会自动进入待机状态，不会发起认证请求。

**开机静默守护上海电机学院校园有线网，掉线后自动复查并重连。** 轻量原生 Windows 托盘程序（基于系统内置 .NET Framework 4.x，无需额外安装运行环境），支持账号密码本地加密保存、智能退避重试、状态色标图标、开机自启与持久化联网日志。

[下载 Windows 安装包](https://github.com/pujipurnamaningrum349-netizen/SDJU-CampusReconnect/releases/latest) · [版本记录](https://github.com/pujipurnamaningrum349-netizen/SDJU-CampusReconnect/releases) · [反馈问题](https://github.com/pujipurnamaningrum349-netizen/SDJU-CampusReconnect/issues) · [使用说明](使用说明.md)

[安装与升级](#安装与升级) · [主要功能](#主要功能) · [界面预览](#界面预览) · [隐私与安全](#隐私与安全) · [常见问题](#常见问题) · [从源码构建](#从源码构建)

## 安装与升级

- [下载最新通用安装包（SDJU-CampusReconnect-Setup.exe）](https://github.com/pujipurnamaningrum349-netizen/SDJU-CampusReconnect/releases/latest/download/SDJU-CampusReconnect-Setup.exe)
- [打开发布页核对版本与 SHA-256 校验值](https://github.com/pujipurnamaningrum349-netizen/SDJU-CampusReconnect/releases/latest)

**运行环境**：Windows 10 / Windows 11（64 位推荐；内置 .NET Framework 4.x，无需安装额外依赖，无需管理员权限）。

**覆盖升级**：下载新版安装包后直接运行安装即可，程序会自动关闭旧版本并覆盖程序文件，`%LocalAppData%\CampusReconnect\` 中已保存的加密账号与联网日志会自动保留。

通用下载名 `SDJU-CampusReconnect-Setup.exe` 与带版本号的 `SDJU-CampusReconnect-Setup-1.0.0.exe` 内容完全相同，任选其一下载即可。如需核对完整性，可在 PowerShell 中运行：

```powershell
Get-FileHash .\SDJU-CampusReconnect-Setup-1.0.0.exe -Algorithm SHA256
```

## 主要功能

- **上海电机学院有线网精准识别**：自动匹配物理以太网网卡及本校网关 `172.29.255.254`；离开本校有线网或断开网线时自动进入待机，不会向其他网络发送凭据。
- **快速掉线复查与自动重连**：在线时每 500ms 轻量探测认证状态，发现异常先复查确认再重连，避免单次网络抖动误触发。
- **智能拒绝原因分类**：区分**临时拒绝**（如宵禁/限制时段、系统繁忙、IP 已在线、Radius 超时等，自动按 30s → 60s → 120s → 300s → 600s 退避重试）与**账号/凭据错误**（如密码错误、欠费、账号冻结等，暂停自动重试并弹窗提醒，防止频繁试错）。
- **状态托盘与会话详情**：托盘图标实时带绿/黄/红/灰状态角标，设置窗口展示当前 IP、在线时长、账户余额（若服务端返回）与本次重连次数。
- **开机自启与路径校验**：可在设置页一键开关当前用户开机自启（`--background` 静默启动到托盘）；若程序移动导致启动路径过期，会主动提示并支持一键更新。
- **持久化联网日志**：最多保留 500 条状态变化记录（`%LocalAppData%\CampusReconnect\network.log`），支持刷新、复制全部、打开目录与清空。
- **极简轻量**：单文件原生程序约 96 KB，无广告、无遥测、无后台浏览器内核。

## 界面预览

| 设置主界面 | 联网日志 |
| :---: | :---: |
| ![设置主界面](docs/settings-preview.png) | ![联网日志](docs/network-log-preview.png) |

## 隐私与安全

- 账号、密码与运营商通过 Windows **DPAPI**（当前用户作用域）加密保存在 `%LocalAppData%\CampusReconnect\settings.bin`，不以明文落盘。
- 程序仅与上海电机学院内网认证服务 `http://10.100.10.130/` 通信，且禁用系统代理，不向任何外网或第三方服务器发送数据。
- 详情请参阅 [SECURITY.md](SECURITY.md)。

## 常见问题

**1. 为什么提示“未检测到校园有线网 · 待机”？**
本工具专为上海电机学院**校园有线网**设计，依赖有线网卡上的本校网关 `172.29.255.254`。纯 Wi-Fi、手机热点或校外网络环境均会进入待机状态。

**2. 账号或运营商怎么选？**
与网页登录页保持一致：填写本校校园网账号、密码，运营商支持 **校园内网**、**中国联通**、**中国移动**。保存后若提示“认证被拒绝 · 已暂停重试”，请核对账号、密码与运营商后重新点击“保存并运行”。

**3. 凌晨断网或系统繁忙会一直弹错锁定吗？**
不会。遇到“当前时间禁止上网”“系统繁忙”等临时拒绝时，程序会进入退避等待并按阶梯间隔自动重试，不会锁定你的设置。

**4. 关闭窗口后程序还在运行吗？**
- 点击 **收起到托盘**（或按 `Esc`）：隐藏窗口并在系统托盘继续后台守护。
- 点击 **关闭并退出**（或右上角 `×`）：完全退出程序并停止守护。

**5. 会影响其他学校使用吗？**
本校网关（`172.29.255.254`）、认证地址（`10.100.10.130`）及 Dr.COM `R3` 运营商代码均按上海电机学院实测配置。其他学校无法直接使用；如需在个人学习中改写，请遵循 [LICENSE](LICENSE) 条款。

## 从源码构建

### 环境要求

- Windows 10 / 11
- .NET SDK（提供 Roslyn `csc.dll` 编译器）及系统自带 .NET Framework 4.x 引用程序集
- Python 3.8+（用于运行 `tests/mock_portal.py` 模拟认证服务测试）
- Inno Setup 6（仅构建安装包时需要，默认路径 `%LocalAppData%\Programs\Inno Setup 6\ISCC.exe`，也可通过环境变量 `INNO_SETUP_COMPILER` 指定）

### 编译与运行测试

```powershell
# 编译程序与测试
.\packaging\Build.ps1

# 完整构建：编译 + 界面渲染/日志测试 + 模拟认证服务测试 + 生成安装包与 SHA256SUMS.txt
.\packaging\build_installer.ps1
```

产物将输出至 `dist/` 目录：
- `dist\SDJU-CampusReconnect-Setup-1.0.0.exe`
- `dist\SDJU-CampusReconnect-Setup.exe`
- `dist\SHA256SUMS.txt`

## 许可协议

**版权所有 © 2026 Sunrise**。本软件采用自定义非商业用途、禁止再分发许可协议：允许个人出于个人及非商业目的下载、安装、运行、学习与修改；未经版权所有者事先书面许可，禁止商业用途、再分发、重新发布或分发修改版本/安装包。

完整条款请查看英文原文 [LICENSE](LICENSE) 及中文译文 [LICENSE.zh-CN.txt](LICENSE.zh-CN.txt)。
