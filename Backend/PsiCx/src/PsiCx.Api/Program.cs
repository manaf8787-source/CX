using PsiCx.Application;
using PsiCx.Api;
using PsiCx.Domain;
using PsiCx.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
// 30 Nov: outside Development the API does not start until every required secret and address is set (StartupChecks lists them all)
var startup = PsiCx.Api.StartupChecks.Check(builder.Configuration, builder.Environment.IsDevelopment());
if (startup.Errors.Count > 0) throw new InvalidOperationException("The API is not set up for this environment:\n- " + string.Join("\n- ", startup.Errors));

builder.Services.AddControllers().AddJsonOptions(o => PsiJson.Configure(o.JsonSerializerOptions));
builder.Services.AddEndpointsApiExplorer();
// Request records are nested in their controllers and some share a name (AcceptRequest), so the schema id carries the controller too.
builder.Services.AddSwaggerGen(o => o.CustomSchemaIds(t => (t.FullName ?? t.Name).Replace("PsiCx.Api.Controllers.", "").Replace("PsiCx.", "").Replace("+", ".")));
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddHttpContextAccessor();

// Storage: PostgreSQL when ConnectionStrings:PsiCx is set, otherwise in memory (development and tests).
var pgConnection = builder.Configuration.GetConnectionString("PsiCx");
if (!string.IsNullOrWhiteSpace(pgConnection))
{
#if POSTGRES
    builder.Services.AddPsiPostgresStores(Npgsql.NpgsqlDataSource.Create(pgConnection));
#else
    throw new InvalidOperationException("ConnectionStrings:PsiCx is set but this build has no PostgreSQL driver (build with UsePostgres=true).");
#endif
}
else builder.Services.AddPsiInMemoryStores();

// The web app (React) runs on another address, so the browser needs to be told it may call this API.
var corsOrigins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddPolicy("web", p => p.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddSingleton<AuditService>();
builder.Services.AddSingleton<ExportGate>();
builder.Services.AddSingleton<UserService>();
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<CollectionService>();
// PropX (29 Nov): the secret comes from Integrations:PropX:Secret (user-secrets or the vault); DNCR and the senders replace the "No" ones
builder.Services.AddSingleton(new PropxOptions(builder.Configuration["Integrations:PropX:Secret"]));
builder.Services.AddSingleton<IDncrRegistry, NoDncrRegistry>();
builder.Services.AddSingleton<IPropxSurveySender, NoPropxSurveySender>();
builder.Services.AddSingleton<PropxService>();
builder.Services.AddSingleton<ShopperCaseService>();
// 29 Nov: survey contact policy (all products) and employee surveys (Survey-Contact-Policy-Backend-Spec.md)
builder.Services.AddSingleton<ISettingValidator, ContactPolicyValidator>();
builder.Services.AddSingleton<ContactPolicyService>();
builder.Services.AddSingleton<IContactGate>(sp => sp.GetRequiredService<ContactPolicyService>());
builder.Services.AddSingleton<SurveyAppService>();
// 30 Nov: product apps (PSI Wallet first) send events; the portal decides and sends the survey (the sender comes with WhatsApp, SMS, email)
builder.Services.AddSingleton<InteractionsTimeline>();
builder.Services.AddSingleton<IProductSurveySender, NoProductSurveySender>();
builder.Services.AddSingleton<ProductEventService>();
builder.Services.AddSingleton<WalletWatchService>();
builder.Services.AddHostedService<PsiCx.Api.Controllers.WalletWatchWorker>();
builder.Services.AddSingleton<IHrSurveySender, NoHrSurveySender>();
builder.Services.AddSingleton(new HrSurveyOptions(builder.Configuration["Integrations:HrSurveys:Secret"] ?? "dev-only-hr-survey-secret", builder.Configuration["Integrations:HrSurveys:LinkBase"] ?? "https://cx.psi.example/s/"));
builder.Services.AddSingleton<HrSurveyService>();
builder.Services.AddHostedService<PsiCx.Api.Controllers.HrSurveyWorker>();
// 29 Nov: in-app notifications (new inbox rows, late rows, escalations, the 07:00 daily brief) and mystery shopper cases in My inbox
builder.Services.AddSingleton<IInboxSource, ShopperCaseInboxSource>();
builder.Services.AddSingleton<INotificationSender, NoNotificationSender>();
builder.Services.AddSingleton<NotificationService>();
builder.Services.AddHostedService<PsiCx.Api.Controllers.NotificationWorker>();
// 29 Nov: the AI team's weekly sample (verdicts, supervisor tests, pass rates)
builder.Services.AddSingleton<WeeklySampleService>();
// 29 Nov: the close-the-loop call list (interview, no answer, re-survey) and its rows in My inbox
builder.Services.AddSingleton<ICloseLoopDncr, NoCloseLoopDncr>();
builder.Services.AddSingleton<ICloseLoopTimeline, CollectionCloseLoopTimeline>();
builder.Services.AddSingleton<CloseLoopService>();
builder.Services.AddSingleton<ISettingValidator, CxAwayValidator>();
builder.Services.AddSingleton<ISettingValidator, ScreenSettingsValidator>();
builder.Services.AddSingleton<ISettingValidator, MsBranchesValidator>();
builder.Services.AddSingleton<IShopperActionDrafter, RuleShopperActionDrafter>();
builder.Services.AddSingleton<IInboxSource, CloseLoopInboxSource>();
builder.Services.AddHostedService<PsiCx.Api.Controllers.PropxDispatchWorker>();
builder.Services.AddSingleton<IVipPatterns, NoVipPatterns>();
builder.Services.AddSingleton<SettingsFixClockInputs>();
builder.Services.AddSingleton<IFixClockInputs>(sp => sp.GetRequiredService<SettingsFixClockInputs>());
builder.Services.AddSingleton<IRulesSource>(sp => sp.GetRequiredService<SettingsFixClockInputs>());
builder.Services.AddSingleton<ISettingValidator, RulesValidator>();
builder.Services.AddSingleton<SignalService>();
builder.Services.AddSingleton<IPatternDirectory>(sp => sp.GetRequiredService<SignalService>());
builder.Services.AddSingleton<ISettingValidator, SurveySetsValidator>();
builder.Services.AddSingleton<SurveyService>();
builder.Services.AddSingleton<ISettingValidator, CallSurveyRuleValidator>();
builder.Services.AddSingleton<ICallSurveyRuleSource, SettingsCallSurveyRuleSource>();
builder.Services.AddSingleton<ICallContactDirectory, InMemoryCallContactDirectory>(); // the CRM + DNCR reader replaces this
builder.Services.AddSingleton<ICallSurveySender, NoCallSurveySender>(); // WhatsApp and SMS senders replace this
builder.Services.AddSingleton<CallSurveyService>();
builder.Services.AddSingleton<ISettingValidator, BrightcallMappingValidator>();
builder.Services.AddSingleton<IBrightcallMappingSource, SettingsBrightcallMappingSource>();
builder.Services.AddSingleton<ISettingValidator, CampaignLinksValidator>();
builder.Services.AddSingleton<ISettingValidator, MarketingAiConfigValidator>();
builder.Services.AddSingleton<IMarketingAiConfigSource, SettingsMarketingAiConfigSource>();
builder.Services.AddSingleton<MarketingAiCampaignService>();
builder.Services.AddSingleton<ICampaignLinkSource, SettingsCampaignLinkSource>();
builder.Services.AddSingleton<IContactProfiles, NoContactProfiles>(); // the CRM and persona reader replaces this
builder.Services.AddSingleton<IMsBuiltinSource, NoBuiltinChecklists>(); // the three built-in checklists replace this
builder.Services.AddSingleton<MsAccessGate>();
builder.Services.AddSingleton<MsChecklistService>();
builder.Services.AddSingleton<MsScenarioService>();
builder.Services.AddSingleton<MsAssignmentService>();
builder.Services.AddSingleton<IInboxSource, MsInboxSource>();
builder.Services.AddSingleton<ISettingValidator, HrPersonaThresholdsValidator>();
builder.Services.AddSingleton<ISettingValidator, HrStageMapValidator>();
builder.Services.AddSingleton<IHrConfigSource, SettingsHrConfigSource>();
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
builder.Services.AddSingleton<IGiftMailer, NoGiftMailer>();
builder.Services.AddSingleton<GiftService>();
builder.Services.AddSingleton<IInboxSource, FixInboxSource>();
builder.Services.AddSingleton<InboxService>();

// Who is calling: a signed session token (Authorization: Bearer ...). Development may also use the X-Dev-* headers.
// Auth:SessionKey is the secret that signs the tokens (32+ characters, kept in the server's secrets, never in the repository).
var sessionKey = builder.Configuration["Auth:SessionKey"];
if (string.IsNullOrWhiteSpace(sessionKey))
{
    if (!builder.Environment.IsDevelopment()) throw new InvalidOperationException("Auth:SessionKey is not set (32+ characters).");
    sessionKey = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)); // development: new key at every start, so tokens die with the process
}
var sessionHours = builder.Configuration.GetValue("Auth:SessionHours", 12);
builder.Services.AddSingleton(sp => new SessionTokens(sessionKey, sp.GetRequiredService<IClock>(), TimeSpan.FromHours(sessionHours)));
builder.Services.AddSingleton<AuthService>();
// The company sign-in (SSO) replaces this verifier; until then only the invitation link signs people in outside Development.
if (builder.Environment.IsDevelopment()) builder.Services.AddSingleton<IIdentityVerifier, DevIdentityVerifier>();
else builder.Services.AddSingleton<IIdentityVerifier, NoIdentityVerifier>();
builder.Services.AddScoped<ICurrentUser, SessionCurrentUser>();

var app = builder.Build();
foreach (var w in startup.Warnings) app.Logger.LogWarning("Start-up check: {Warning}", w);

// Tables are created on first start (CREATE TABLE IF NOT EXISTS, safe to repeat). Turn off with Storage:CreateTables=false.
if (app.Services.GetService<System.Data.Common.DbDataSource>() is { } dataSource && app.Configuration.GetValue("Storage:CreateTables", true))
    await PsiCx.Infrastructure.Postgres.PgSchema.ApplyAsync(dataSource);

// The sample directory (the prototype's people and two custom roles), for development only. Never in production.
if (app.Environment.IsDevelopment())
    await SampleDirectory.SeedAsync(app.Services.GetRequiredService<IUserStore>(), app.Services.GetRequiredService<ICustomRoleStore>());

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseCors("web");
app.UseMiddleware<SessionMiddleware>();
app.UseAuthorization();
app.MapControllers();
app.Run();

// Needed by the test project (WebApplicationFactory).
public partial class Program { }
