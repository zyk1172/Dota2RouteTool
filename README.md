# Dota 2 网络助手

Windows 上的 Dota 2 中继诊断工具。选择国际服或蒸汽平台，再选择东南亚等匹配目的地，即可比较从当前电脑经各 Steam SDR 入口到该目的地的候选线路。

- 「目的地测速」分别显示本机到入口的 ICMP 往返延迟、Valve 配置中的中继段典型延迟及总估算。选择目的地后，测速完成时会自动屏蔽总估算超过 100 ms 的中继地址，阈值和自动屏蔽可在设置中调整。手动屏蔽保留，缺数据的地址保持原状，历史缓存仅供显示。设置有效的 `dota2.exe` 路径后才能应用规则。也可预览并应用估算延迟最低的若干入口。实际对局的匹配区由游戏内设置决定，Steam SDR 会选择对局路径。
- 「中继管理」可按节点或地址设置屏蔽、搜索筛选、批量修改和撤销、保存预设，或在 Dota 2 启动时应用指定的预设。规则只作用于指定的 `dota2.exe` 及对应中继地址和端口。旧版的命名 Dota 2 预设可导入国际服。
- 「设置」可调整自动测速、新节点屏蔽、Windows 登录时启动、关闭和最小化到托盘、退出时解除屏蔽、中英文界面和版本检查。托盘菜单支持预设及清除规则。防火墙关闭时会提示规则可能无法生效。
- 数据库位于 `%LOCALAPPDATA%\Dota2RouteTool\sdr.sqlite`。两套配置独立保存，出厂快照支持首次断网启动。服务器配置约每小时检查，也可立即刷新。可导入和导出应用自己的 JSON 快照。手动导入的数据仅用于诊断，防火墙使用 Valve 成功返回的配置或内置快照。

Valve 建议约每小时检查 SDR 配置。接口的 HTTP 缓存时长和服务器实际变更周期是独立的，Valve 未公布固定名单变更时间表。[Valve 文档](https://partner.steamgames.com/doc/features/multiplayer/steamdatagramrelay)

匹配区映射来自 Dota 2 客户端构建 27041011 的 `scripts/matchgroups.txt` 和 `scripts/regions.txt`，维护入口为 `DestinationRoutes`。内置快照来自 `ISteamApps/GetSDRConfig/v1`，固定 `appid=570`，分别使用 `realm=steamglobal` 和 `realm=steamchina`。维护初始数据时分别替换两个嵌入 JSON，同步记录下载时间，并运行测试核对变化。

在 Windows 10/11 x64 上使用 .NET 10 SDK 可运行 `dotnet build -c Release` 和 `dotnet test -c Release`。可发布自包含的单文件应用：

```powershell
dotnet publish SteamRouteTool/SteamRouteTool.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

应用需要管理员权限来管理 Windows 防火墙。若仍使用原版 Steam Route Tool，其整机规则需在原工具中管理。

Windows 界面使用 [WPF UI](https://github.com/lepoco/wpfui) 的 Fluent 主题、控件和动效。

本项目基于 eyyMinda 维护的 [Steam Route Tool](https://github.com/eyyMinda/SteamRouteTool) 和 Froody 的[原始项目](https://github.com/dfrood/SteamRouteTool)。授权遵循 [GPL-3.0](LICENSE)。Dota 2 属于 Valve，本项目是独立社区工具。
