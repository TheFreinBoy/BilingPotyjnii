using Billing.Core.Recommendations;
using Billing.Web.Infrastructure;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Три рекомендовані тарифи та симулятор споживання (FR 2.3.1, 2.3.2, US20).</summary>
public class RecommendationsModel(RecommendationService recommendations) : AppPage
{
    public UsageProfile Profile { get; private set; } = UsageProfile.Empty;
    public IReadOnlyList<Recommendation> Items { get; private set; } = [];

    public async Task OnGetAsync()
    {
        Profile = await recommendations.ProfileAsync(UserId);
        Profile = Profile with
        {
            DataMb = Math.Min(Profile.DataMb, 102400), Minutes = Math.Min(Profile.Minutes, 3000),
            Sms = Math.Min(Profile.Sms, 1000), RoamingMb = Math.Min(Profile.RoamingMb, 5000),
        };
        Items = await recommendations.RecommendAsync(UserId, Profile);
    }
}
