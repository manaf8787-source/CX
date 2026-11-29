using PsiCx.Application;
using PsiCx.Api;
using PsiCx.Domain;
using PsiCx.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers().AddJsonOptions(o => PsiJson.Configure(o.JsonSerializerOptions));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddHttpContextAccessor();

// Storage: in memory until the database is chosen with the CTO (EF Core stores replace these two lines).
builder.Services.AddSingleton<IAuditStore, InMemoryAuditStore>();
builder.Services.AddSingleton<ISettingsStore, InMemorySettingsStore>();
builder.Services.AddSingleton<IUserStore, InMemoryUserStore>();
builder.Services.AddSingleton<ICustomRoleStore, InMemoryCustomRoleStore>();
builder.Services.AddSingleton<AuditService>();
builder.Services.AddSingleton<UserService>();
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<IFixStore, InMemoryFixStore>();
builder.Services.AddSingleton<IInvestigationStore, InMemoryInvestigationStore>();
builder.Services.AddSingleton<IVipPatterns, NoVipPatterns>();
builder.Services.AddSingleton<SettingsFixClockInputs>();
builder.Services.AddSingleton<IFixClockInputs>(sp => sp.GetRequiredService<SettingsFixClockInputs>());
builder.Services.AddSingleton<IRulesSource>(sp => sp.GetRequiredService<SettingsFixClockInputs>());
builder.Services.AddSingleton<ISettingValidator, RulesValidator>();
builder.Services.AddSingleton<ISignalStore, InMemorySignalStore>();
builder.Services.AddSingleton<SignalService>();
builder.Services.AddSingleton<IPatternDirectory>(sp => sp.GetRequiredService<SignalService>());
builder.Services.AddSingleton<ISettingValidator, SurveySetsValidator>();
builder.Services.AddSingleton<ISurveyResponseStore, InMemorySurveyResponseStore>();
builder.Services.AddSingleton<SurveyService>();
builder.Services.AddSingleton<ISettingValidator, CallSurveyRuleValidator>();
builder.Services.AddSingleton<ICallSurveyRuleSource, SettingsCallSurveyRuleSource>();
builder.Services.AddSingleton<ICallSurveyStore, InMemoryCallSurveyStore>();
builder.Services.AddSingleton<ICallContactDirectory, InMemoryCallContactDirectory>(); // the CRM + DNCR reader replaces this
builder.Services.AddSingleton<ICallSurveySender, NoCallSurveySender>(); // WhatsApp and SMS senders replace this
builder.Services.AddSingleton<CallSurveyService>();
builder.Services.AddSingleton<ISettingValidator, BrightcallMappingValidator>();
builder.Services.AddSingleton<IBrightcallMappingSource, SettingsBrightcallMappingSource>();
builder.Services.AddSingleton<IAiCallStore, InMemoryAiCallStore>();
builder.Services.AddSingleton<ISettingValidator, CampaignLinksValidator>();
builder.Services.AddSingleton<ISettingValidator, MarketingAiConfigValidator>();
builder.Services.AddSingleton<IMarketingAiConfigSource, SettingsMarketingAiConfigSource>();
builder.Services.AddSingleton<MarketingAiCampaignService>();
builder.Services.AddSingleton<ICampaignLinkSource, SettingsCampaignLinkSource>();
builder.Services.AddSingleton<IContactTouchStore, InMemoryContactTouchStore>();
builder.Services.AddSingleton<IContactProfiles, NoContactProfiles>(); // the CRM and persona reader replaces this
builder.Services.AddSingleton<IMsChecklistStore, InMemoryMsChecklistStore>();
builder.Services.AddSingleton<IMsScenarioStore, InMemoryMsScenarioStore>();
builder.Services.AddSingleton<IMsAssignmentStore, InMemoryMsAssignmentStore>();
builder.Services.AddSingleton<IMsBuiltinSource, NoBuiltinChecklists>(); // the three built-in checklists replace this
builder.Services.AddSingleton<MsAccessGate>();
builder.Services.AddSingleton<MsChecklistService>();
builder.Services.AddSingleton<MsScenarioService>();
builder.Services.AddSingleton<MsAssignmentService>();
builder.Services.AddSingleton<IInboxSource, MsInboxSource>();
builder.Services.AddSingleton<ISettingValidator, HrPersonaThresholdsValidator>();
builder.Services.AddSingleton<ISettingValidator, HrStageMapValidator>();
builder.Services.AddSingleton<IHrConfigSource, SettingsHrConfigSource>();
builder.Services.AddSingleton<IHrStore, InMemoryHrStore>();
builder.Services.AddSingleton<HrEngine>();
builder.Services.AddSingleton<HrDirectoryService>();
builder.Services.AddSingleton<HrSlaService>();
builder.Services.AddSingleton<HrSyncService>();
builder.Services.AddSingleton<HrExportService>();
builder.Services.AddSingleton<ISettingChangeHook, HrSettingsHook>();
builder.Services.AddSingleton<AiCallService>();
builder.Services.AddSingleton<CampaignLinkService>();
builder.Services.AddSingleton<ContactRepeatService>();
builder.Services.AddHostedService<CallSurveyDispatcher>();
builder.Services.AddSingleton<FixService>();
builder.Services.AddSingleton<IGiftStore, InMemoryGiftStore>();
builder.Services.AddSingleton<IGiftMailer, NoGiftMailer>();
builder.Services.AddSingleton<GiftService>();
builder.Services.AddSingleton<IInboxSource, FixInboxSource>();
builder.Services.AddSingleton<InboxService>();

// Who is calling: headers in Development only; everywhere else every call is 401 until sign-in (SSO) exists.
if (builder.Environment.IsDevelopment()) builder.Services.AddScoped<ICurrentUser, DevCurrentUser>();
else builder.Services.AddScoped<ICurrentUser, NoCurrentUser>();

var app = builder.Build();

// The sample directory (the prototype's people and two custom roles), for development only. Never in production.
if (app.Environment.IsDevelopment())
    await SampleDirectory.SeedAsync(app.Services.GetRequiredService<IUserStore>(), app.Services.GetRequiredService<ICustomRoleStore>());

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();
app.Run();

// Needed by the test project (WebApplicationFactory).
public partial class Program { }
