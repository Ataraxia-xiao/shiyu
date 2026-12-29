using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Shiyu.App.Infrastructure;
using Shiyu.App.ViewModels;
using Shiyu.Application.Ai;
using Shiyu.Application.Common;
using Shiyu.Application.Data;
using Shiyu.Application.Lexicon;
using Shiyu.Application.Profile;
using Shiyu.Application.Stats;
using Shiyu.Application.Study;
using Shiyu.Domain.Abstractions;
using Shiyu.Infrastructure.Ai;
using Shiyu.Infrastructure.Data;
using Shiyu.Infrastructure.Repositories;
using Shiyu.Infrastructure.Sound;
using Shiyu.Infrastructure.Speech;
using Shiyu.Infrastructure.System;

namespace Shiyu.App;

public partial class App : System.Windows.Application
{
    public static IServiceProvider Services { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        try
        {
            Services = BuildServices();
            WireEvents(Services);
            // 窗口先展示，数据库建库/种子数据在 MainViewModel.InitializeAsync 中异步完成，避免启动阻塞 UI 线程
            var window = new MainWindow { DataContext = Services.GetRequiredService<MainViewModel>() };
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show("拾语启动失败：" + ex.Message, "拾语", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void WireEvents(IServiceProvider services)
    {
        var bus = services.GetRequiredService<IEventBus>();
        var achievements = services.GetRequiredService<AchievementService>();
        var log = services.GetRequiredService<IAppLogger>();
        // 每次提交评分后异步评估成就，避免用户必须打开统计页才解锁徽章
        bus.Subscribe<ReviewCompletedEvent>(evt =>
        {
            _ = Task.Run(async () =>
            {
                try { await achievements.EvaluateAsync(evt.UserId); }
                catch (Exception ex) { log.Error("成就自动评估失败", ex); }
            });
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { (Services as IDisposable)?.Dispose(); } catch { }
        base.OnExit(e);
    }

    private static IServiceProvider BuildServices()
    {
        var services = new ServiceCollection();

        // 基础设施
        services.AddSingleton(new SqliteDb(AppPaths.DbPath));
        services.AddSingleton<DatabaseInitializer>();
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IAppLogger>(_ => new FileAppLogger(AppPaths.LogDirectory));
        services.AddSingleton<IEventBus>(sp => new InMemoryEventBus(sp.GetRequiredService<IAppLogger>()));
        services.AddSingleton<AppNavigation>();
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ISecretProtector, DpapiSecretProtector>();
        services.AddSingleton<IAiConfigResolver, AiConfigResolver>();
        services.AddSingleton<ILlmProvider>(_ => new OpenAiCompatibleLlmProvider());
        services.AddSingleton<ISpeechService, SapiSpeechService>();
        services.AddSingleton<ISpeechRecognitionService, SapiSpeechRecognitionService>();
        services.AddSingleton<ISoundFeedbackService, ChimeSoundFeedbackService>();

        // 仓储
        services.AddSingleton<IUserRepository, SqliteUserRepository>();
        services.AddSingleton<ISettingsRepository, SqliteSettingsRepository>();
        services.AddSingleton<IAppMetaRepository, SqliteAppMetaRepository>();
        services.AddSingleton<SqliteWordbookRepository>();
        services.AddSingleton<IWordbookRepository>(sp => sp.GetRequiredService<SqliteWordbookRepository>());
        services.AddSingleton<IWordRepository>(sp => sp.GetRequiredService<SqliteWordbookRepository>());
        services.AddSingleton<IStudyRepository, SqliteStudyRepository>();
        services.AddSingleton<IAchievementRepository, SqliteAchievementRepository>();
        services.AddSingleton<IAiCacheRepository, SqliteAiCacheRepository>();
        services.AddSingleton<IChatRepository, SqliteChatRepository>();
        services.AddSingleton<IDictionaryStore, EmbeddedDictionary>();

        // 应用服务
        services.AddSingleton(sp => new ProfileService(
            sp.GetRequiredService<IUserRepository>(), sp.GetRequiredService<ISettingsRepository>(),
            sp.GetRequiredService<IAppMetaRepository>(), sp.GetRequiredService<IPasswordHasher>(),
            sp.GetRequiredService<IClock>(), sp.GetRequiredService<IWordbookRepository>()));
        services.AddSingleton<SettingsService>();
        services.AddSingleton<StudyService>();
        services.AddSingleton<WordbookService>();
        services.AddSingleton<LookupService>();
        services.AddSingleton<StatsService>();
        services.AddSingleton<AchievementService>();
        services.AddSingleton<AiService>();
        services.AddSingleton(sp => new DataTransferService(
            sp.GetRequiredService<IStudyRepository>(), sp.GetRequiredService<IChatRepository>(),
            sp.GetRequiredService<IAchievementRepository>(), sp.GetRequiredService<IClock>(),
            sp.GetRequiredService<IAppMetaRepository>(), sp.GetRequiredService<IAiCacheRepository>()));

        // 视图模型
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<StudyViewModel>();
        services.AddSingleton<WordbooksViewModel>();
        services.AddSingleton<AiViewModel>();
        services.AddSingleton<StatsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<OnboardingViewModel>();
        services.AddSingleton<WordLookupViewModel>();

        return services.BuildServiceProvider();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try { Services?.GetService<IAppLogger>()?.Error("界面未处理异常", e.Exception); } catch { }
        MessageBox.Show("发生了一个小问题：" + e.Exception.Message + "\n\n已记录到日志，可继续使用。", "拾语", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
