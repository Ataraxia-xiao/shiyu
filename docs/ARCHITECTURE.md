# 拾语（Shiyu）技术架构设计

| 项目 | 内容 |
| --- | --- |
| 文档版本 | **v1.0（已对齐）** |
| 日期 | 2026-12-24 |
| 对应需求 | `docs/PRD.md` v1.0 |
| 架构风格 | Windows 原生桌面应用 + 分层架构（MVVM + 端口适配器 / Clean Architecture） |

---

## 1. 技术选型与理由

| 层 | 选型 | 理由 |
| --- | --- | --- |
| 语言/运行时 | **C# / .NET 10 (LTS)** | Windows 桌面原生开发主力，长期支持，性能好，SDK 已安装到用户目录 |
| 桌面 UI | **WPF**（`net10.0-windows`） | Windows 原生桌面框架、成熟稳定、XAML 声明式 UI、数据绑定 + 动画能力强、无需额外运行时打包（发布可自包含） |
| 架构模式 | **MVVM** + 依赖注入 | View/ViewModel/Service 解耦；使用 `Microsoft.Extensions.DependencyInjection` 做组合根 |
| MVVM 基类 | `CommunityToolkit.Mvvm` | 源生成器 `[ObservableProperty]` / `[RelayCommand]`，减少样板代码，业界标准 |
| 数据库 | **SQLite**（`Microsoft.Data.Sqlite`）+ 手写 SQL 迁移 | 单文件、零安装、事务完整；WAL 模式支持并发读；Repository 抽象可替换 |
| 缓存 | SQLite `ai_cache` 表（按用户+功能隔离，TTL 过期 + 写入时清理） | 零额外依赖；随备份/重置可清理 |
| 语音 | **System.Speech**（Windows SAPI） | 原生离线 TTS，支持英音/美音（取决于系统语音包），无需网络 |
| AI | OpenAI 兼容 Chat Completions（`HttpClient` + SSE 解析） | 兼容美团内部 LLM 网关/DeepSeek/vLLM；`ILlmProvider` 接口可替换 |
| 密钥保护 | Windows DPAPI（`ProtectedData`，CurrentUser） | API Key 加密存储，仅当前 Windows 用户可解密 |
| 密码哈希 | `Rfc2898DeriveBytes`（PBKDF2-HMAC-SHA256，随机盐，12 万次迭代） | .NET 内置，安全无额外依赖 |
| 日志 | 轻量文件日志（`shiyu.log`，超过 2MB 轮转为 `.old`，`%LOCALAPPDATA%\Shiyu\logs`） | 零依赖、含异常堆栈、可排查问题 |
| 测试 | **xUnit** + 临时 SQLite 文件 | .NET 标准测试框架；覆盖算法、服务、并发幂等 |
| 发布 | `dotnet publish -c Release -r win-x64` | 可产出框架依赖或自包含单文件 exe，双击即用 |

> 说明：`prototype/` 下的 HTML 高保真原型只用于设计阶段评审与视觉基准，不参与最终产品运行。

---

## 2. 解决方案结构

```text
shiyu/
├─ docs/
│  ├─ PRD.md                         # 产品需求文档 v1.0
│  └─ ARCHITECTURE.md                # 本文件
├─ prototype/                        # M1：可点击高保真 HTML 原型（设计评审用）
├─ Shiyu.sln
├─ src/
│  ├─ Shiyu.Domain/                  # 领域层：实体、枚举、SRS 纯算法、端口接口（零外部依赖）
│  │  ├─ Entities/                   # Word, Wordbook, UserWordState, ReviewLog, StudySession, User, ...
│  │  ├─ Enums/                      # ReviewRating, WordState, StudyMode, ...
│  │  ├─ Srs/                        # SrsEngine（纯函数调度）、SrsState
│  │  └─ Abstractions.cs             # IStudyRepository, IWordbookRepository, ILlmProvider, ...
│  ├─ Shiyu.Application/             # 应用层：用例服务、DTO、编排、校验
│  │  ├─ Profile/                    # ProfileService, AuthService, SettingsService
│  │  ├─ Lexicon/                    # WordbookService, WordImportService
│  │  ├─ Study/                      # StudyService, TimeBudget, WordPlan, SpeakingEvaluator
│  │  ├─ Stats/                      # StatsService, AchievementService, StreakCalculator
│  │  ├─ Ai/                         # AiService, PromptBuilder, AiModels
│  │  └─ Common/                     # OperationResult, IClock, IEventBus, TimeBudget
│  ├─ Shiyu.Infrastructure/          # 基础设施层：端口适配器
│  │  ├─ Persistence/                # SqliteDbContext, Migrations, Sqlite*Repository
│  │  ├─ Data/                       # DatabaseInitializer（5 本内置词书种子 + 词形词典 + 仓储）
│  │  ├─ Ai/                         # OpenAiCompatibleProvider, DegradingLlmProvider, RateLimiter, SingleFlight
│  │  ├─ Speech/                     # SystemSpeechService
│  │  ├─ Security/                   # PasswordHasher, DpapiSecretStore
│  │  ├─ Settings/                   # AppPaths, EnvConfig, JsonSettingsStore
│  │  └─ Logging/                    # FileLogger
│  └─ Shiyu.App/                     # 表现层：WPF 应用
│     ├─ App.xaml(.cs)               # 组合根：DI 注册、启动初始化（迁移/种子/单实例）
│     ├─ Views/                      # 页面与窗口（XAML）
│     ├─ ViewModels/                 # 页面 ViewModel（MVVM）
│     ├─ Controls/                   # 自定义控件（环形进度、热力图、卡片、Toast）
│     ├─ Themes/                     # Light/Dark 资源字典、颜色令牌、控件样式
│     ├─ Converters/                 # 值转换器
│     └─ Services/                   # NavigationService, DialogService, ToastService, WindowService
├─ tests/
│  └─ Shiyu.Tests/                   # xUnit：SRS、服务、并发幂等、导入、统计
└─ scripts/
   ├─ publish.ps1                    # 发布脚本（生成 publish/win-x64 exe）
   └─ run.ps1                        # 开发启动脚本
```

### 2.1 依赖规则（低耦合硬约束）

```text
Shiyu.App  ──▶ Shiyu.Application ──▶ Shiyu.Domain
   │                  ▲
   └──▶ Shiyu.Infrastructure ──┘（实现 Domain/Application 定义的端口，仅在组合根注入）
```

- `Shiyu.Domain`：**不引用任何 NuGet / 框架 / WPF / SQLite**；只含 POCO、枚举、纯函数、接口。
- `Shiyu.Application`：只引用 Domain；不引用 WPF、SQLite、`HttpClient` 具体实现（通过接口调用）。
- `Shiyu.Infrastructure`：引用 Domain/Application，实现仓储、LLM、TTS、加密、缓存、日志等适配器。
- `Shiyu.App`：只引用 Application + Infrastructure（用于 DI 组装），ViewModel 只依赖 Application 接口/DTO，不直接访问数据库或 `HttpClient`。
- 跨模块不直接访问对方表/仓储内部：`Stats` 通过 `Study` 公开服务/只读查询接口或领域事件（`review.completed`）协作。

---

## 3. 核心领域模型与 SRS 算法

### 3.1 实体

```csharp
public enum ReviewRating { Again = 1, Hard = 2, Good = 3, Easy = 4 }
public enum WordState { New, Learning, Relearning, Review, Mastered }
public enum StudyMode { Standard, Quick, Spelling, Listening, Quiz }

public sealed record SrsState(
    WordState State, double EaseFactor, int IntervalDays, int Repetitions,
    int Lapses, DateTimeOffset? DueAt, DateTimeOffset? LastReviewedAt);
```

### 3.2 调度规则（`SrsEngine.Schedule(SrsState prev, ReviewRating rating, DateTimeOffset now)`）

| 评分 | 新/学习中 | 复习中 | 易度 EF | 间隔 |
| --- | --- | --- | --- | --- |
| Again(1) | → Learning/Relearning，10 分钟后到期，当轮重现 | → Relearning，10 分钟后到期 | -0.20（下限 1.3） | 重置 0/短间隔 |
| Hard(2) | → Learning，+1 天 | 间隔 ×1.2 | -0.15（下限 1.3） | 最小 1 天 |
| Good(3) | → Learning/Review，+1 天或标准间隔 | 间隔 × EF | 不变 | 标准 |
| Easy(4) | → Review，+2 天起 | 间隔 × EF × 1.3 | +0.15 | 更快 |

- 复习阶段标准间隔：首次 Good = 1 天，第二次 = 6 天，之后 = `round(prevInterval × EF)`（SM-2 经典公式），上限 180 天。
- 进入 `Mastered` 条件：`State == Review && Repetitions >= 4 && IntervalDays >= 21`。
- `Mastered` 词若评 `Again` 则回落 `Relearning`。
- 所有阈值集中在 `SrsEngine` 常量中，纯函数、无 `DateTime.Now` 直接调用（时间由参数注入），可完全确定性单测。

### 3.3 时间预算（`TimeBudget`）

- 复习词估算 15 秒/词，新词估算 25 秒/词，Again 重现余量 10%。
- 给定 `budgetMinutes`：`maxReviews = floor(budget*0.6/0.25)`，`maxNew` 受 `daily_new_limit`（默认按预算 30% 时间）与剩余预算约束；`Quick` 模式 `maxReviews = min(12, 到期数)`，无到期时取 3 个新词。
- 队列组装顺序：到期 `Review/Relearning`（按 `DueAt` 升序）→ 到期 `Learning` → `New`（按词书顺序/难度）。

---

## 4. 数据库设计（SQLite，位于 `%LOCALAPPDATA%\Shiyu\shiyu.db`）

| 表 | 关键字段 | 约束/索引 |
| --- | --- | --- |
| `users` | `id`, `username`(nullable), `password_hash`(nullable), `display_name`, `is_local`, `created_at` | `username` 唯一（非空时） |
| `user_settings` | `user_id` PK/FK, `daily_minutes`, `level`, `theme`, `new_words_per_session`, `ai_base_url`, `ai_model`, `ai_api_key_protected`, `ai_timeout_ms` | 1:1 |
| `wordbooks` | `id`, `slug`, `title`, `description`, `level`, `tags`, `is_builtin`, `owner_user_id`(nullable), `created_at` | `slug` 唯一 |
| `words` | `id`, `spelling`(小写归一唯一), `phonetic_uk`, `phonetic_us`, `part_of_speech`, `meaning_cn`, `example_en`, `example_cn`, `mnemonic`, `difficulty` | `spelling` 唯一 |
| `wordbook_words` | `wordbook_id`, `word_id`, `position` | PK(`wordbook_id`,`word_id`) |
| `user_wordbooks` | `user_id`, `wordbook_id`, `created_at` | PK(`user_id`,`wordbook_id`) |
| `user_word_states` | `user_id`, `word_id`, `state`, `ease_factor`, `interval_days`, `repetitions`, `lapses`, `due_at`, `last_reviewed_at`, `first_learned_at`, `updated_at` | PK(`user_id`,`word_id`)；索引(`user_id`,`due_at`) |
| `review_logs` | `id`(客户端 `reviewId`, 幂等主键), `user_id`, `session_id`, `word_id`, `rating`, `prev_state`, `next_state`, `elapsed_ms`, `created_at` | PK(`id`)；索引(`user_id`,`created_at`)、(`session_id`) |
| `study_sessions` | `id`, `user_id`, `budget_minutes`, `mode`, `status`, `planned_count`, `reviewed_count`, `new_count`, `again_count`, `started_at`, `ended_at` | 索引(`user_id`,`started_at`) |
| `user_achievements` | `user_id`, `achievement_id`, `unlocked_at` | PK(`user_id`,`achievement_id`) |
| `ai_cache` | `cache_key` PK, `feature`, `content`, `model`, `created_at`, `expires_at` | `expires_at` 索引 |
| `ai_chat_messages` | `id`, `user_id`, `scene`, `role`, `content`, `created_at` | 索引(`user_id`,`scene`,`created_at`) |
| `app_meta` | `key` PK, `value`（如 `current_user_id`、`schema_version`） | — |

**迁移机制**：启动时执行 `CREATE TABLE IF NOT EXISTS` 建表，并用 `PRAGMA table_info` 检测后按需 `ALTER TABLE` 补列；`meta.seed_data_version` 记录种子版本，版本变化时批量 upsert 内置词书与词条，版本一致时跳过反序列化与写库。

**SQLite 并发设置**：
```sql
PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA foreign_keys = ON;
PRAGMA busy_timeout = 5000;
```

---

## 5. 应用服务与关键流程

### 5.1 模块与服务

| 模块 | 服务 | 说明 |
| --- | --- | --- |
| Profile | `ProfileService` / `AuthService` / `SettingsService` | 本地档案自动创建、注册/登录本地账号、设置读写、DPAPI 密钥存取 |
| Lexicon | `WordbookService` / `WordImportService` | 词书列表/详情/加入退出、查词、CSV/JSON 导入（逐行校验去重） |
| Study | `StudyService` / `TimeBudget` / `WordPlan` / `SpeakingEvaluator` | 计划预览、会话创建与队列组装、评分调度（幂等）、结束汇总（区分 Completed/Abandoned）、口语评测 |
| Stats | `StatsService` / `AchievementService` / `StreakCalculator` | 首页数据、掌握度分布、热力图、预测、周报、成就解锁 |
| Ai | `AiService` / `PromptBuilder` | 单词卡、对话（流式）、造句批改、阅读、测验；统一走 `ILlmProvider` + 限流/缓存/并发治理 |

### 5.2 一次学习会话

```text
StudyView（ViewModel）
  │ 1. 用户选择 5/15/30 分钟，点击开始
  ▼
StudySessionService.CreateSessionAsync(userId, budgetMinutes, mode)
  │ ├─ 查询到期复习（索引 user_id, due_at）与可学新词
  │ ├─ TimeBudget 计算数量并裁剪队列
  │ └─ 创建 study_sessions，返回 StudySessionDto（含 items）
  ▼
逐词学习：闪卡翻面 → 评分（ReviewRating）
  ▼
ReviewService.SubmitReviewAsync(userId, sessionId, wordId, reviewId, rating, elapsedMs)
  │ ├─ 若 review_logs 已存在该 reviewId → 直接返回首次结果（幂等）
  │ ├─ 读 user_word_states（不存在按 New 初始化）
  │ ├─ SrsEngine.Schedule(prev, rating, now) → next
  │ ├─ 事务：INSERT review_logs + UPSERT user_word_states + 更新 study_sessions 计数
  │ ├─ 发布 ReviewCompletedEvent（App 组合根订阅后异步评估成就）
  │ └─ 返回 next state + 会话进度
  ▼
FinishSessionAsync → 汇总（新学/复习/Again/正确率/用时）→ 刷新 Dashboard
```

**幂等与并发保护**：`review_logs.id` 为主键，重复 `reviewId` 时捕获唯一约束冲突并查询首条记录返回；写操作通过 `SqliteWriteGate`（`SemaphoreSlim(1,1)`）串行进入短事务，避免 SQLITE_BUSY；服务层无共享可变状态。

### 5.3 并发与性能设计

1. **异步全链路**：仓储、服务、网络、语音接口全为 `Task`/`ValueTask`；WPF 命令使用 `AsyncRelayCommand`，DB/网络操作不占用 UI 线程。
2. **线程安全**：单例服务只依赖线程安全组件；AI 结果缓存持久化在 SQLite `ai_cache`（按用户隔离）；AI 在途合并使用锁 + `TaskCompletionSource` 实现 single-flight；限流用 `lock` 保护的滑动窗口。
3. **数据库写并发**：WAL 允许读并发；写经 `SqliteWriteGate` 串行 + 短事务；连接使用 `Microsoft.Data.Sqlite` 连接池；每个仓储方法使用参数化命令。
4. **AI 治理**：
   - 限流：每用户滑动窗口/令牌桶（默认 10 次/分钟，可配）。
   - 并发上限：全局 `SemaphoreSlim(4)`（可配），超时 `CancellationTokenSource` 链接用户取消令牌。
   - 在途合并：相同功能 + 相同参数 + 相同用户/水平 → 共享同一个上游请求。
   - 缓存：键 = `u:{userId}:feature:规范化参数`（单词卡 30 天、查词 90 天），命中直接返回。
   - 降级：未配置 Key、超时、HTTP 错误、解析失败 → 返回内置模板并标记 `degraded=true`。
5. **事件驱动成就**：App 组合根订阅 `ReviewCompletedEvent`，用 `Task.Run` 异步评估成就，不阻塞 UI 与评分提交。
6. **性能验证**：xUnit 并发测试（`Parallel.ForEachAsync` 500 次评分提交同一/不同 `reviewId`）、启动耗时日志、界面操作无阻塞（异步命令）。

---

## 6. WPF 界面架构

### 6.1 导航与页面

- `MainWindow`：自定义侧边导航（首页 / 学习 / 词书 / AI 助手 / 统计 / 设置）+ 顶部状态栏（当前档案、今日连续打卡、主题切换）+ 内容 `ContentControl`。
- 页面（`UserControl`）：
  - `OnboardingView`：三步引导（选词书 → 目标时长 → 水平）。
  - `DashboardView`：时间选择器（5/15/30/自定义）+ 目标环 + 连续打卡 + 到期/新词数 + 一键开始。
  - `StudyView`：闪卡/拼写/听音/测验会话，含进度条、翻面动画、四档评分、结束汇总。
  - `WordbooksView` / `WordbookDetailView`：词书卡片、加入/退出、词条列表、导入/新建自定义词书、查词。
  - `AiHubView`：左侧子导航或 Tab（AI 单词卡 / 情景对话 / 造句批改 / 分级阅读 / 专项测验）；流式文本实时追加；未配置时展示配置引导。
  - `StatsView`：掌握度环图、热力图、14 天柱状图、预测列表、成就墙、周报卡片。
  - `SettingsView`：档案切换/登录、每日目标、水平、主题、AI 配置（DPAPI 存储、掩码显示）、导入导出、重置。
- 弹窗/轻提示：`ToastService`（成就解锁、保存成功、AI 降级提示）；`DialogService`（确认导出/重置、导入结果）。

### 6.2 MVVM 约定

- ViewModel 继承 `ObservableObject`（CommunityToolkit.Mvvm），命令使用 `[RelayCommand]`，属性 `[ObservableProperty]`。
- 通过构造函数注入 Application 服务与导航服务，不出现 `new SqliteConnection` / `new HttpClient`。
- 页面级状态（学习会话队列、当前卡片、翻面动画状态、计时器）保存在对应 ViewModel；跨页面共享状态（当前用户、主题、Toast）放在 `AppState` 单例服务。
- 转换器/样式集中管理：颜色、圆角、字体、阴影、深色主题全部通过 `ResourceDictionary` + `DynamicResource` 实现主题切换。

### 6.3 视觉设计语言

- 浅色"纸感"：背景 `#F6F4EE`（暖纸白），卡片 `#FFFFFF`，主色墨绿 `#1F6F5C`，强调琥珀 `#D98E2B`，文字墨黑 `#1C2421` / 次要 `#6B7570`。
- 深色主题：背景 `#121614`，卡片 `#1B211E`，主色亮墨绿 `#4FBF9F`，文字 `#E8EDE9`。
- 圆角 16/12px，柔和阴影，大留白；字体 Segoe UI Variable / Microsoft YaHei UI，数字使用等宽/表格数字。
- 动效：卡片 3D 翻面（ScaleX 缩放切换）、进度条平滑过渡、Toast 淡入淡出、按钮按压反馈。

---

## 7. AI 抽象层

```csharp
public interface ILlmProvider
{
    bool IsConfigured { get; }
    Task<LlmResult> CompleteAsync(LlmRequest request, CancellationToken ct = default);
    IAsyncEnumerable<string> StreamAsync(LlmRequest request, CancellationToken ct = default);
}
```

- `OpenAiCompatibleLlmProvider`：配置来自 `AiConfig`（Base URL / API Key / Model / Timeout）；POST `{baseUrl}/v1/chat/completions`（自动适配已带 `/v1` 或 `/chat/completions` 的地址），`stream=true` 时解析 SSE `data:` 行提取 `choices[0].delta.content`；流式按空闲超时重置计时，错误向上抛出由上层降级。
- 降级在 `AiService` 内完成：未配置 / 限流 / 异常 / 超时 / 解析失败时返回内置模板内容并标注 `Degraded=true`，同时记录日志。
- `AiService`：统一入口，先过限流 → 缓存 → single-flight → provider；按功能构造 Prompt（集中 `PromptBuilder`）；JSON 响应做容错提取（截取首个 `{...}` 并 `JsonSerializer` 反序列化，失败回退纯文本）。
- API Key 存储：设置页保存时用 `DpapiSecretStore.Protect(key)` → Base64 写入 `user_settings.ai_api_key_protected`；调用时解密到内存；界面仅显示掩码。
- 环境变量覆盖（可选）：`SHIYU_AI_BASE_URL` / `SHIYU_AI_API_KEY` / `SHIYU_AI_MODEL`（也兼容 `OPENAI_*`）优先于数据库配置，方便开发与临时注入。

---

## 8. 语音（TTS）设计

- 端口：`ISpeechService { Task SpeakAsync(string text, Accent accent, CancellationToken ct); void Stop(); bool IsAvailable { get; } }`。
- 适配器：`SystemSpeechService` 使用 `System.Speech.Synthesis.SpeechSynthesizer`；启动时查询已安装英文语音（`InstalledVoice` 中 `Culture` 为 `en-US`/`en-GB`），按口音偏好选择；无英文语音时 `IsAvailable=false`，界面禁用发音按钮并提示。
- 语音朗读在后台线程执行，不阻塞 UI；再次点击可停止或重播。

---

## 9. 配置与路径

| 项 | 位置/默认值 | 说明 |
| --- | --- | --- |
| 数据目录 | `%LOCALAPPDATA%\Shiyu\` | 自动创建 |
| 数据库 | `%LOCALAPPDATA%\Shiyu\shiyu.db` | SQLite WAL |
| 日志 | `%LOCALAPPDATA%\Shiyu\logs\shiyu.log` | 超过 2MB 轮转为 `.old` |
| 导出文件 | 用户通过保存对话框选择 | JSON |
| `SHIYU_DATA_DIR` | 空 | 可选：覆盖数据目录（便于测试/便携） |
| `SHIYU_AI_BASE_URL` / `SHIYU_AI_API_KEY` / `SHIYU_AI_MODEL` | 空 | 可选：覆盖 AI 配置（也兼容 `OPENAI_*`） |
| `SHIYU_AI_RATE_LIMIT_PER_MIN` | `10` | AI 限流 |
| `SHIYU_AI_GLOBAL_CONCURRENCY` | `4` | AI 并发上限 |
| `SHIYU_LOG_LEVEL` | `Info` | 日志级别 |

---

## 10. 测试与质量策略

| 层级 | 工具 | 覆盖内容 |
| --- | --- | --- |
| 单元测试（Domain） | xUnit | `SrsEngine` 全分支：新词/复习词四档评分、EF 下限、间隔上限、mastered 判定、Again 重现、时间边界；`TimeBudget` 预算分配 |
| 服务测试（Application） | xUnit + 临时 SQLite | 档案创建、词书加入、队列组装顺序、评分幂等（同 reviewId 重放）、会话汇总、统计口径、导入解析与去重 |
| 并发测试 | xUnit `Task.WhenAll`/`Parallel.ForEachAsync` | 500 次并发评分（同 reviewId 与不同 reviewId 混合）无重复/无丢失；缓存 single-flight 只触发一次上游 |
| 构建质量 | `dotnet build -warnaserror` | 全解决方案零警告构建 |
| 界面走查 | 启动应用 + 截图 | 各页面布局、主题切换、引导流程、学习会话、AI 未配置降级提示 |

---

## 11. 构建、运行与发布

```powershell
# 开发运行（首次会自动建库、迁移、写入内置词库）
dotnet run --project src/Shiyu.App

# 运行测试
dotnet test

# 发布（框架依赖，体积小；目标机器需 .NET 10 Desktop Runtime）
dotnet publish src/Shiyu.App -c Release -r win-x64 --self-contained false -o publish/win-x64

# 发布（自包含单文件，目标机器无需安装运行时）
dotnet publish src/Shiyu.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish/win-x64-standalone
```

- 单实例：应用启动时创建命名 `Mutex`，重复启动时激活已有窗口（或提示）。
- 全局异常：`DispatcherUnhandledException` + `AppDomain.UnhandledException` 记录日志并提示，不静默崩溃。

---

## 12. 风险与技术对策

| 风险 | 对策 |
| --- | --- |
| WPF 界面美观度与开发效率 | 先产 HTML 高保真原型确立设计令牌；WPF 使用统一资源字典与自定义控件；每完成一页启动截图走查 |
| .NET SDK 仅安装在用户目录 | 脚本/README 中写清路径 `%USERPROFILE%\.dotnet\dotnet.exe`；发布自包含 exe 后用户可不依赖 SDK |
| OpenAI 兼容网关差异 | 仅用标准 `/chat/completions` 协议；Base URL 可配；流式解析对非标准响应容错；失败降级 |
| System.Speech 缺少英文语音 | 启动检测可用语音，缺失时禁用发音按钮并提示，其余功能不受影响 |
| SQLite 并发写冲突 | WAL + 写信号量 + 短事务 + 幂等主键；并发测试验证 |
| 内置词库体量 | 每本种子 ≥ 30 词、结构支持千级；支持 CSV/JSON 导入扩充，不阻塞核心交付 |
