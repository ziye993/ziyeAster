# ZiyeAster（本机双坐席 MVP）

自用 Windows 11 专业版双本地坐席：两块屏 + 两套键鼠，按需启用，默认不开机自启。

## 仓库结构

```
docs/                 需求与详细设计
src/common/           驱动/用户态共享协议头文件
src/driver/           KMDF HID/键鼠上层过滤驱动
src/shared/           C# 配置、枚举、IPC、驱动客户端
src/service/          Windows 服务（编排）
src/panel/            WPF 控制面板
src/agent/            座位 2 会话内输入注入代理
scripts/              安装/卸载脚本
config/               配置样例
```

## 构建（用户态）

```powershell
dotnet build ZiyeAster.sln -c Debug
```

## 构建（驱动）

本机 VS 的 `Microsoft.Net.CoreRuntime.ImportBefore.targets` 已损坏（全 0），普通 msbuild 会失败。可用任一下面方式：

```powershell
# 方式 A：管理员修复后走正常 WDK/msbuild
.\scripts\Fix-Msbuild-And-Build-Driver.ps1

# 方式 B：手动 cl/link（已验证可用）
cmd /c "call `"D:\APP\VS\Prod\Common7\Tools\VsDevCmd.bat`" -arch=amd64 && scripts\Build-Driver-Manual.cmd"
```

产物：`artifacts\driver\x64\Debug\ZiyeAsterHidFilter.sys`

## 安装（管理员）

1. 确认测试签名已开：`bcdedit /enum | findstr testsigning`
2. `.\scripts\Install-Driver.ps1` → **重启一次**
3. `.\scripts\Install-Service.ps1`
4. 运行 `artifacts\panel\ZiyeAster.Panel.exe`

## 使用流程

1. 面板中为座位 1/2 各选键盘、鼠标、显示器并保存
2. 用「切换用户」登录 `zwd`，再切回 `ziye993`（保留会话，勿注销）
3. 点「启用」
4. 「停用」或退出面板 → 注销座位 2 + 驱动恢复透传

## 注意

- 真·双控制台桌面（ASTER 级显示隔离）见 `docs/详细设计.md`；MVP 先做输入隔离 + 会话附着
- 调试期请退出 ToDesk / GameViewer
- 仅保证本机；换键鼠在 UI 里重新归属即可
