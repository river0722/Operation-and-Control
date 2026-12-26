# 贡献指南

感谢你愿意改进 Operation and Control。提交 Issue 或 Pull Request 之前，请先阅读本指南。

## 开始之前

- 提交 Bug 前请先搜索已有的 [Issues](https://github.com/river0722/Operation-and-Control/issues)。
- 安全问题请按 [SECURITY.md](SECURITY.md) 的流程私下报告，不要公开 Issue。
- 参与本项目即表示同意遵守 [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)。

## 开发环境

- Windows 10/11 x64，.NET Framework 3.5
- Visual Studio 的 .NET 桌面开发工具（含 MSBuild）
- PowerShell 5.1 或更高版本

## 构建与测试

```powershell
# 编译（Release）
.\scripts\build.ps1 -Configuration Release

# 编译并运行全部模拟检查
.\scripts\build.ps1 -Configuration Release -Test
```

更多说明见 [docs/software/README.md](docs/software/README.md)。测试不访问硬件，可在普通 Windows 开发机上运行。

## 提交改动

1. 从 `main` 新建短生命周期分支，例如 `feat/xxx`、`fix/xxx`、`docs/xxx`、`chore/xxx`。
2. 保持改动聚焦，每次提交只做一件事。
3. 提交信息参照 [Conventional Commits](https://www.conventionalcommits.org/zh-hans/)：`feat: 新增...`、`fix: 修复...`、`docs: 更新...`、`refactor: 重构...`、`test: 补充...`、`chore: 维护...`。
4. 推送分支后，在 GitHub 上向 `main` 提交 Pull Request，并按模板填写说明。
5. 等待 CI（Build and test）通过后再合并。

## 代码与文档约定

- 遵循 [.editorconfig](.editorconfig) 的缩进与换行约定。
- 不提交 `bin/`、`obj/`、`.vs/`、`output/` 等生成物（见 [.gitignore](.gitignore)）。
- 修改文档时同步更新 [docs/README.md](docs/README.md)。
- 新增或修改行为请同时补充 `tests/` 下的测试。
