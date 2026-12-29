# Spike 副本相对 Motty `internal/rdpcore` 的改动

上游来源：Motty `283281b3` 内的 `internal/rdpcore`（MIT，源自 `bouncyball-git/gopher-rdp`）。本目录仅用于 PoC：

1. 移除 `utls.Config.DisableCBCRecordSplitting`（仅影响旧版 Windows TLS 1.0 兼容；当前 Homebrew/upstream utls 无此字段），以便独立编译。
2. `redirection_test.go` 的脚本化服务器扩展为可与 FreeRDP 3.35 互通：标准 GCC Connect Response/Demand Active 能力、`bbErrorInfo` 空 blob、直接 NTLM CredSSP 分支、输入 PDU 捕获。
3. 新增 `poc_freerdp_test.go` 与 `poc_helpers_test.go` 执行 PoC 断言。
4. 未复制生产客户端所需之外的 Motty 应用代码；保留 MIT LICENSE/NOTICE。
