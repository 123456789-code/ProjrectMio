# ProjectMio 仓库工作规则

## 编译通过后自动 Commit & Push

在本项目中，每次完成代码/文档改动并通过全量编译（`dotnet build ProjectMio.slnx` 0 错误，且测试通过）后，自动执行一次 Git 提交与推送：

1. **提交前安全检查**：先运行 `git status` 检查变更列表，确保不误提交本地隐私配置（`*.local.json`）、运行态数据（`runtime/`、`*.sqlite*`）、构建/前端产物（`bin/`、`obj/`、`web/dist/`）、工具二进制（`tools/`）或与本次改动无关的临时/素材文件（如根目录原始图片、IDE 自动生成的 `launchSettings.json`）。
2. **自动 Commit**：仅暂存本次任务相关的受控变更，使用清晰的 Conventional Commits 风格提交信息（如 `feat(...): ...`、`fix(...): ...`、`refactor(...): ...`、`docs(...): ...`）。
3. **自动 Push**：检查已配置远程仓库后（`git remote` 非空），自动执行 `git push` 推送当前分支；若尚未配置远程仓库或推送失败，向用户明确汇报原因。
