# 扫描结果目录

创建提示词时尚未执行扫描，本目录没有扫描结论。

各 AI 只在 `results/<job-id>/<run-id>/` 写自己的报告、JSON 和派生表，不覆盖别人的目录，不在这里保存游戏原始资产、反编译全文、DLL 或存档。

原始输出、命令日志、索引和一次性扫描脚本统一放在 Git 已忽略的 `artifacts/game-scans/<job-id>/<run-id>/`。先读上级 `00-COMMON.md` 的证据与覆盖率要求。
