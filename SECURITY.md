# Security Policy / 安全说明

## 支持版本

| 版本 | 是否支持安全更新 |
| --- | --- |
| 1.0.x | 支持 |

## 隐私与安全设计

- **仅连接校内私有认证地址**：程序仅与上海电机学院校园有线网 Dr.COM 认证服务（`http://10.100.10.130/`）通信，不接入任何第三方服务器、统计或遥测服务，且显式禁用系统代理（`request.Proxy = null`）。
- **本地凭据加密**：账号、密码与运营商选择通过 Windows 当前用户 DPAPI（`ProtectedData` / `DataProtectionScope.CurrentUser`）加密保存至 `%LocalAppData%\CampusReconnect\settings.bin`，不以明文落盘。
- **网关绑定校验**：仅在检测到校园有线网网关 `172.29.255.254` 且处于同子网的物理以太网网卡时才发送认证请求，避免在家庭宽带、热点或 VPN 环境下误发送凭据。
- **无管理员权限需求**：程序与安装包均在当前用户空间运行与安装（`PrivilegesRequired=lowest`），仅写入当前用户的 `HKCU\...\Run`（开启开机自启时）。

## 漏洞反馈

如发现安全问题，请通过本仓库的 GitHub Issues 或直接联系版权所有者反馈；请勿在公开 Issue 中附带个人学号、校园网密码或包含敏感信息的日志文件。
