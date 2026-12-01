# 🤖 AI 设置（全局）

> 入口：主页设置 → **AI 设置**　配置：`Config\ai\config.json`　Key：DPAPI 密文

这是全程序共用的 AI 接入配置。所有有 AI 功能的工具（目前是 Live2D 桌宠的 AI 聊天、AppData 清理的 AI 分析，以后新增的 AI 工具会自动加入）都使用这里的同一套 API，不需要每个工具重复填 Key。

## 能设置什么

| 项 | 说明 |
| --- | --- |
| 启用 AI 功能 | 全程序总开关，默认关；关掉后所有工具的 AI 功能都不可用 |
| API Key | DeepSeek / OpenAI 兼容服务的 Key；只保存 Windows DPAPI 密文，换 Windows 用户 / 换电脑要重填；**不会随配置导出** |
| 接口地址 | 默认 `https://api.deepseek.com`；可填中转站 / 本地 OpenAI 兼容服务 |
| 模型 | 默认 `deepseek-flash`；也可填 `deepseek-v4-pro` 或其它服务商模型名 |
| 思考强度 | 关闭 / 低 / 中 / 高；关闭最省 token，打开更聪明但更慢、更贵 |
| token 预算 | 单次请求最大 token（1 ~ 32768，默认 400） |
| temperature | 0 ~ 2，默认 0.7；分析 / 整理类任务建议低一些 |
| AI 分析时允许联网搜索 | 全局默认值；具体工具仍可单独关闭 |

## 按工具启用

「API 设置」下面会自动列出**当前所有实现 AI 功能的工具**（工具实现 `YuLiangToolkit.Core.AI.IAiTool` 就会出现在这里）。可以单独关掉某个工具的 AI，而不影响其它工具；关掉后这个工具不会再调用 AI，重新打开即可恢复。

以后新增 AI 工具时：

1. 工具实现 `IAiTool`（提供 `AiFeatureName` / `AiFeatureDescription`）；
2. 在需要 AI 的地方调用 `AiRuntime.ChatAsync(工具Id, request)`；
3. 设置页的「按工具启用」会自动多出一行，不需要改设置页。

## 测试连接

点「测试连接」会发一条极短请求验证 Key / 地址 / 模型，不写聊天记录、不消耗太多 token。

## 开发扩展

- 新模型服务：实现 `IAiProvider` 并调用 `AiRuntime.RegisterProvider(id, factory)`，配置里的 `providerId` 指定它；
- 新搜索服务：实现 `IAiWebSearchProvider` 并赋给 `AiWebSearch.Provider`；
- 新场景（分析 / 总结 / 写作 / 对话）：构造不同的 `AiChatRequest` 即可，不用改 Core；
- 详细接口与注释见 `src/YuLiangToolkit.Core/AI/`。

## 安全说明

- Key 只在发起请求时从 DPAPI 解密到内存；落盘只有 `dpapi:...` 密文。
- 配置导入导出把 `Config\ai\` 视为凭据目录，整目录不导出、导入时跳过。
- 本设置页只影响 AI 能力，不改变各工具自己的业务设置。
