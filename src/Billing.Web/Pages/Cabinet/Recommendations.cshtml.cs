using Billing.Core.Recommendations;
using Billing.Web.Infrastructure;

namespace Billing.Web.Pages.Cabinet;

/// <summary>Три рекомендовані тарифи та симулятор споживання (FR 2.3.1, 2.3.2, US20).</summary>
public class RecommendationsModel(RecommendationService recommendations) : AppPage
{
    /// <summary>Реалістичні межі повзунків симулятора: 80 ГБ, 3000 хв, 500 SMS, 3 ГБ роумінгу.</summary>
    public const int MaxDataMb = 81920, MaxMinutes = 3000, MaxSms = 500, MaxRoamingMb = 3072;

    public UsageProfile Profile { get; private set; } = UsageProfile.Empty;
    public IReadOnlyList<Recommendation> Items { get; private set; } = [];

    public async Task OnGetAsync()
    {
        Profile = await recommendations.ProfileAsync(UserId);
        Profile = Profile with
        {
            DataMb = Math.Min(Profile.DataMb, MaxDataMb), Minutes = Math.Min(Profile.Minutes, MaxMinutes),
            Sms = Math.Min(Profile.Sms, MaxSms), RoamingMb = Math.Min(Profile.RoamingMb, MaxRoamingMb),
        };
        Items = await recommendations.RecommendAsync(UserId, Profile);
    }
}
