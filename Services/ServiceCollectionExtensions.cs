using NaughtyCommits.Interfaces;

namespace NaughtyCommits.Services;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddNaughtyCommitsServices(this IServiceCollection services)
    {
        services.AddScoped<IGitHubCommitService, GitHubCommitService>();
        services.AddScoped<ICommitScoringService, CommitScoringService>();
        services.AddScoped<IRoastService, RoastService>();
        services.AddScoped<IAuthSettingsService, AuthSettingsService>();
        services.AddScoped<IAuditCache, AuditCache>();
        services.AddScoped<IAuditService, AuditService>();
        services.AddScoped<IDemoAuditService, DemoAuditService>();
        return services;
    }
}
