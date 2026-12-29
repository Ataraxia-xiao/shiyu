# 拾语（Shiyu）—— 碎片时间 · 拾语成章

面向职场人的 **Windows 原生桌面英语学习工具**：时间自适应 + 复习优先（SM-2）+ AI 增强（可降级）。
.NET 10 + WPF 原生应用，单机运行，本地 SQLite 存储，不依赖浏览器与网络。

---

## 功能特性

- **时间自适应**：首页可按词数排课（词卡学习 `30 / 60 / 100 / 150` 词），或按分钟预算选择专项训练（听写 / 填空 / 同义替换 / 口语跟读，`5 / 15 / 30 / 45` 分钟），复习优先于新词；「极速复习」模式最多 30 个到期复习，无到期时兜底 10 个新词。
- **SM-2 改良调度**：四档评分（Again / Hard / Good / Easy），Again 当轮末尾重现；词条状态 `new → learning → review → mastered`，易度下限 1.3，间隔上限 180 天。
- **幂等 + 并发安全**：每次评分带客户端 `reviewId` 幂等键；SQLite WAL + 单写信号量 + 短事务，500 并发提交无重复、无丢失。
- **5 本内置词书（约 8800 词）**：雅思词汇真经、雅思词根+联想（乱序便携版）、剑桥商务英语 BEC 词汇、雅思阅读考点词 538、雅思听力同义替换 179；支持 CSV / JSON 批量导入与自定义词书（导入仅限自己的词书，内置词书受保护）。
- **AI 学习助手（可降级）**：OpenAI 兼容接口，支持 AI 单词卡、情景对话（流式）、造句批改、分级阅读、专项测验；未配置或调用失败时自动降级为内置模板，核心学习 100% 可用。
- **本地档案与多账号**：默认免登录本地档案，打开即用；也可在设置页注册/登录本地账号（PBKDF2 加盐哈希），多档案数据隔离。
- **统计与激励**：今日目标、连续打卡、掌握度分布、12 周热力图、14 天复习量、未来 7 天预测、成就徽章。
- **细节体验**：Windows 原生 TTS（英/美音，随系统语音包降级）、快捷键（空格翻面、1~4 评分、Esc 退出）、浅色/深色主题、JSON 数据导出/导入/重置。
- **安全**：AI API Key 使用 Windows DPAPI 加密保存，界面仅展示掩码；全部 SQL 参数化。

---

## 快速开始

环境要求：**Windows 10 1809+ / Windows 11（x64）**，.NET SDK 10（已安装到 `%USERPROFILE%\.dotnet`）。

```powershell
# 开发运行（首次自动建库、迁移、写入内置词库）
.\scripts\run.ps1

# 使用隔离数据目录运行（不影响正式数据）
.\scripts\run.ps1 -UseIsolatedData

# 运行全部测试
& "$env:USERPROFILE\.dotnet\dotnet.exe" test

# 发布可执行程序
.\scripts\publish.ps1
```

若 `dotnet` 不在 PATH 中，可使用完整路径 `C:\Users\<用户名>\.dotnet\dotnet.exe`。

### 发布产物

`scripts\publish.ps1` 会在 `publish\` 下生成：

| 目录 | 说明 |
| --- | --- |
| `publish\win-x64\` | 框架依赖版本，体积小，目标机器需安装 .NET 10 Desktop Runtime |
| `publish\win-x64-standalone\` | 自包含单文件 `Shiyu.App.exe`，目标机器无需安装运行时，双击即用 |

---

## 使用说明

1. 首次启动进入三步引导：选择词书 → 每日目标词数 → 自评水平，完成后进入首页（设置页新建/登录的新档案也会自动弹出引导）。
2. 首页选择词数或专项时长，点击「开始学习」进入会话：空格翻面，数字键 `1~4` 评分，`Esc` 退出。
3. 在「词书」页加入/退出词书、查看词条、新建自定义词书、导入 CSV/JSON、左上角搜索查词。
4. 在「AI 助手」页使用五个 AI 功能；未配置时展示降级模板与配置引导。
5. 在「设置」页配置 AI（Base URL / API Key / Model）、切换主题、管理本地账号、导出/导入/重置数据。

### AI 配置

在「设置 → AI 配置」填写任意 OpenAI 兼容网关的 Base URL、API Key、Model 即可（例如内部 LLM 网关 / DeepSeek 等）。也可用环境变量覆盖：

| 环境变量 | 说明 |
| --- | --- |
| `SHIYU_AI_BASE_URL` | OpenAI 兼容接口地址（如 `https://host/v1`；也兼容 `OPENAI_BASE_URL`） |
| `SHIYU_AI_API_KEY` | API Key（也兼容 `OPENAI_API_KEY`） |
| `SHIYU_AI_MODEL` | 模型名（也兼容 `OPENAI_MODEL`） |
| `SHIYU_DATA_DIR` | 覆盖本地数据目录（便携运行/测试） |

---

## 数据与日志

| 项 | 位置 |
| --- | --- |
| 数据库 | `%LOCALAPPDATA%\Shiyu\shiyu.db`（SQLite，WAL 模式） |
| 日志 | `%LOCALAPPDATA%\Shiyu\logs\shiyu.log`（超过 2MB 轮转为 `shiyu.log.old`） |
| 导出备份 | 由用户在保存对话框中选择路径（JSON） |

---

## 项目结构

```text
shiyu/
├─ docs/                     # PRD 与架构设计
├─ prototype/                # 设计阶段高保真 HTML 原型（仅视觉/交互评审基准）
├─ scripts/                  # run.ps1 / publish.ps1
├─ src/
│  ├─ Shiyu.Domain/          # 实体、枚举、SRS 纯函数、端口接口
│  ├─ Shiyu.Application/     # 用例服务（Profile/Lexicon/Study/Stats/Ai/Data）
│  ├─ Shiyu.Infrastructure/  # SQLite、OpenAI 兼容适配器、SAPI TTS、DPAPI、日志
│  └─ Shiyu.App/             # WPF 界面（MVVM）
└─ tests/Shiyu.Tests/        # xUnit：SRS / 时间预算 / 导入 / 集成 / 并发幂等 / AI 降级
```

依赖方向：`Shiyu.App → Shiyu.Application → Shiyu.Domain`，`Shiyu.Infrastructure` 仅在组合根实现端口注入。

---

## 文档

- [产品需求文档（PRD）](docs/PRD.md)
- [技术架构设计](docs/ARCHITECTURE.md)
