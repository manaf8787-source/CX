using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using PsiCx.Application;
using PsiCx.Infrastructure.Postgres;

namespace PsiCx.Infrastructure;

/// <summary>The one place that decides where data lives: in memory (development, tests) or in PostgreSQL.</summary>
public static class StorageRegistration
{
    public static IServiceCollection AddPsiInMemoryStores(this IServiceCollection s)
    {
        s.AddSingleton<IAuditStore, InMemoryAuditStore>();
        s.AddSingleton<ISettingsStore, InMemorySettingsStore>();
        s.AddSingleton<IUserStore, InMemoryUserStore>();
        s.AddSingleton<ICustomRoleStore, InMemoryCustomRoleStore>();
        s.AddSingleton<IFixStore, InMemoryFixStore>();
        s.AddSingleton<IInvestigationStore, InMemoryInvestigationStore>();
        s.AddSingleton<ISignalStore, InMemorySignalStore>();
        s.AddSingleton<ISurveyResponseStore, InMemorySurveyResponseStore>();
        s.AddSingleton<ICallSurveyStore, InMemoryCallSurveyStore>();
        s.AddSingleton<IAiCallStore, InMemoryAiCallStore>();
        s.AddSingleton<IContactTouchStore, InMemoryContactTouchStore>();
        s.AddSingleton<IMsChecklistStore, InMemoryMsChecklistStore>();
        s.AddSingleton<IMsScenarioStore, InMemoryMsScenarioStore>();
        s.AddSingleton<IMsAssignmentStore, InMemoryMsAssignmentStore>();
        s.AddSingleton<IHrStore, InMemoryHrStore>();
        s.AddSingleton<IGiftStore, InMemoryGiftStore>();
        s.AddSingleton<ICollectionStore, InMemoryCollectionStore>();
        s.AddSingleton<IPropxStore>(_ => new PgPropxStore(new InMemoryDocs()));
        s.AddSingleton<IShopperCaseStore>(_ => new PgShopperCaseStore(new InMemoryDocs()));
        s.AddSingleton<ISurveyContactStore>(_ => new PgSurveyContactStore(new InMemoryDocs()));
        s.AddSingleton<IHrSurveyStore>(_ => new PgHrSurveyStore(new InMemoryDocs()));
        s.AddSingleton<INotificationStore>(_ => new PgNotificationStore(new InMemoryDocs()));
        s.AddSingleton<IWeeklySampleStore>(_ => new PgWeeklySampleStore(new InMemoryDocs()));
        s.AddSingleton<ICloseLoopStore>(_ => new PgCloseLoopStore(new InMemoryDocs()));
        s.AddSingleton<IProductEventStore>(_ => new PgProductEventStore(new InMemoryDocs()));
        return s;
    }

    /// <summary>Same stores, kept in PostgreSQL. Pass an NpgsqlDataSource (it is a DbDataSource).</summary>
    public static IServiceCollection AddPsiPostgresStores(this IServiceCollection s, DbDataSource db)
    {
        s.AddSingleton(db);
        s.AddSingleton<IDocs, PgDocs>();
        s.AddSingleton<IAuditStore, PgAuditStore>();
        s.AddSingleton<ISettingsStore, PgSettingsStore>();
        s.AddSingleton<IUserStore, PgUserStore>();
        s.AddSingleton<ICustomRoleStore, PgCustomRoleStore>();
        s.AddSingleton<IFixStore, PgFixStore>();
        s.AddSingleton<IInvestigationStore, PgInvestigationStore>();
        s.AddSingleton<ISignalStore, PgSignalStore>();
        s.AddSingleton<ISurveyResponseStore, PgSurveyResponseStore>();
        s.AddSingleton<ICallSurveyStore, PgCallSurveyStore>();
        s.AddSingleton<IAiCallStore, PgAiCallStore>();
        s.AddSingleton<IContactTouchStore, PgContactTouchStore>();
        s.AddSingleton<IMsChecklistStore, PgMsChecklistStore>();
        s.AddSingleton<IMsScenarioStore, PgMsScenarioStore>();
        s.AddSingleton<IMsAssignmentStore, PgMsAssignmentStore>();
        s.AddSingleton<IHrStore, PgHrStore>();
        s.AddSingleton<IGiftStore, PgGiftStore>();
        s.AddSingleton<ICollectionStore, PgCollectionStore>();
        s.AddSingleton<IPropxStore, PgPropxStore>();
        s.AddSingleton<IShopperCaseStore, PgShopperCaseStore>();
        s.AddSingleton<ISurveyContactStore, PgSurveyContactStore>();
        s.AddSingleton<IHrSurveyStore, PgHrSurveyStore>();
        s.AddSingleton<INotificationStore, PgNotificationStore>();
        s.AddSingleton<IWeeklySampleStore, PgWeeklySampleStore>();
        s.AddSingleton<ICloseLoopStore, PgCloseLoopStore>();
        s.AddSingleton<IProductEventStore, PgProductEventStore>();
        return s;
    }
}
