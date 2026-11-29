# Spec Delta

## REMOVED Requirements

### Requirement: 上游配置与持久化

### Requirement: 上游生命周期与状态

### Requirement: 工具聚合与命名空间

### Requirement: 内置管理工具

### Requirement: 调用路由与错误语义

### Requirement: 上游调用的时限与取消

### Requirement: 管理页面与访问控制

### Requirement: 下游传输形态限定为标准输入输出

### Requirement: 进程退出时的资源释放与通道纪律

> 能力 `mcp/proxy` 整体移除：MCP 聚合代理经维护者实测判定废弃，测试路径改为真实 agent 直连 `logcat-mcp`。全部 9 条需求随本 change 撤销，capability 目录随 archive 删除。原文见 `openspec/changes/archive/2026-11-27-mcp-proxy/specs/mcp/proxy/spec.md`。
