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
# HID 过滤驱动
cmd /c "call `"D:\APP\VS\Prod\Common7\Tools\VsDevCmd.bat`" -arch=amd64 && scripts\Build-Driver-Manual.cmd"

# DisplayBind 控制面（GPU 直输阶段2，与 HID 分离）
cmd /c "call `"D:\APP\VS\Prod\Common7\Tools\VsDevCmd.bat`" -arch=amd64 && scripts\Build-DisplayBind-Manual.cmd"
```

产物：

- `artifacts\driver\x64\Debug\ZiyeAsterHidFilter.sys`
- `artifacts\driver\x64\Debug\ZiyeAsterDisplayBind.sys`

## 安装（管理员）

1. 确认测试签名已开：`bcdedit /enum | findstr testsigning`
2. `.\scripts\Install-Driver.ps1` → **重启一次**（HID）
3. `.\scripts\Install-DisplayBind.ps1` → `.\scripts\Verify-DisplayBind.ps1`（显示控制面，可选）
4. `.\scripts\Install-Service.ps1`
5. 运行 `artifacts\panel\ZiyeAster.Panel.exe`

## 使用流程

1. 面板中为座位 1/2 各选键盘、鼠标、显示器并保存
2. 用「切换用户」登录 `zwd`，再切回 `ziye993`（保留会话，勿注销）
3. 显示模式：
   - **RDP（保留）**：副屏靠 DisplayHost/mstsc
   - **GPU 直输（默认）**：阶段2 仅验证 DisplayBind IOCTL；真·副屏绑定见 `docs/GPU直输-调研与模块设计.md` §8/§9
4. 点「启用」
5. 「停用」或退出面板 → 撤显示绑定 + 注销座位 2 + 驱动恢复透传

## 注意

- 真·双控制台桌面进度与救援：`docs/GPU直输-调研与模块设计.md`
- DisplayBind 救援（不动 HID）：`.\scripts\Emergency-Uninstall-DisplayBind.ps1`
- 调试期请退出 ToDesk / GameViewer
- 仅保证本机；换键鼠在 UI 里重新归属即可
