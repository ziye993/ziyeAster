# 隔离仍失败 → 字符串策略修复（2026-08-12）

## 现状
- UpperFilters 顺序已正确：`ZiyeAsterHidFilter, kbdclass/mouclass`
- 仍无隔离：高度怀疑 **实例 ID 哈希** 用户态/内核不一致 → seat2 设备查表失败 → 全部当 seat1 透传

## 修复
驱动协议改为 **直接匹配 InstanceId 字符串**（大小写不敏感），不再依赖哈希。
版本升到 **0.2**。新增 `GET_STATS`：`ConnectHookedCount` / `DivertEnqueueCount` 可验证是否真在 divert。

## 请管理员执行（会重启）
```powershell
cd c:\Users\ziye993\Desktop\workshop\ziyeAster\scripts
.\Prepare-Isolation.ps1
```

重启后：
```powershell
.\Verify-Passthrough.ps1
# 面板：确认座位2键鼠归属 → 启用
.\Verify-Isolation.ps1
# 按提示晃座位2鼠标，Divert 必须上升
```

停用后如需彻底干净：面板停用 → `shutdown /r /t 0`
