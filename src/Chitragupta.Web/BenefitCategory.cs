namespace Chitragupta.Web;

internal static class BenefitCategory
{
    private const string Dining = "Dining & groceries";
    private const string Travel = "Travel & rides";
    private const string Other = "Other";

    public static int SortOrder(string category) => category switch
    {
        Dining => 0,
        Travel => 1,
        Other => 3,
        _ => 2,
    };

    public static string OfferName(string benefitId, string name) =>
        Slug(benefitId).StartsWith("doordash-", StringComparison.Ordinal)
        || benefitId == "chase-doordash-rewards:monthly-10pct-off"
            ? "DoorDash"
            : name;

    // The catalog's benefit IDs are stable across card products and display name changes.
    // Use the benefit part of the ID so the same offer stays together across cards.
    public static string For(string benefitId) => Slug(benefitId) switch
    {
        "dining-credit" or "doordash-grocery" or "doordash-grocery-1" or "doordash-grocery-2" or
        "doordash-promo" or "doordash-promos" or "doordash-restaurant" or "dunkin-credit" or
        "food-beverage-reward" or "grubhub-credit" or "home-chef-credit" or "inkind-dining-credit" or
        "instacart-credit" or "meal-delivery-credit" or "monthly-10pct-off" or "resy-credit"
            => Dining,

        "aa-vacations-credit" or "admirals-club-passes" or "air-canada-credit" or "air-travel-credit" or
        "airbnb-experiences-credit" or "airline-credit" or "airline-fee-credit" or "airline-incidental-credit" or
        "alaska-lounge-passes" or "all-access-club-passes" or "anniversary-free-night" or "avis-budget-credit" or
        "blacklane-credit" or "business-lounge-vouchers" or "business-upgrades" or "clear-plus-credit" or
        "companion-certificate" or "companion-coupon" or "companion-discount" or "companion-ticket" or
        "courtesy-upgrade-international" or "courtesy-upgrade-south-america" or "delta-stays-credit" or
        "duty-free-coupons" or "farelock-credit" or "flight-credit" or "free-night-award" or "free-night-reward" or
        "global-companion-award-25k" or "hilton-credit" or "hilton-resort-credit" or "hotel-benefit" or
        "hotel-credit" or "hyatt-credit" or "hyatt-leverage" or "inflight-admirals-credit" or "inflight-credit" or
        "inflight-wifi-credit" or "jetblue-vacations-credit" or "jsx-credit" or "korean-air-lounge-vouchers" or
        "lounge-passes" or "lyft-credit" or "omni-free-night" or "priority-pass-visits" or "renowned-hotels-credit" or
        "resort-rewards-dollars" or "reward-flight-credit" or "rideshare-credit" or "select-hotels-credit" or
        "sky-club-guest-passes" or "station-lounge-pass" or "the-edit-credit" or "ticket-discount-coupon" or
        "ticket-discount-coupons" or "travel-center-credit" or "travel-credit" or "trueblue-travel-credit" or
        "turo-credit" or "united-club-passes" or "united-hotels-credit" or "united-travel-credit" or
        "united-travelbank" or "upgrade-coupon" or "virgin-hotels-third-night" or "wifi-passes"
            => Travel,

        "dell-bonus-credit" or "dell-credit" or "gift-card-credit" or "walmart-plus" or
        "walmart-plus-credit" or "wholesale-club-credit" => "Shopping",

        "digital-entertainment-credit" or "disney-streaming-credit" or "siriusxm-credit" or
        "streaming-credit" or "stubhub-credit" or "theme-park-credit" => "Entertainment",

        "equinox-credit" or "lululemon-credit" or "oura-credit" or "peloton-credit" => "Health & fitness",

        "adobe-credit" or "advertising-software-credit" or "chatgpt-business-credit" or "expensify-credit" or
        "google-workspace-credit" or "indeed-credit" or "software-credit" or "squarespace-credit" or
        "wireless-credit" or "ziprecruiter-credit" or "zo-membership-credit" => "Business",

        "bilt-cash" or "flexible-business-credit" or "lifestyle-credit" or "splurge-credit" or
        "uber-cash" or "uber-one-credit" => "Flexible",

        _ => Other,
    };

    private static string Slug(string benefitId) => benefitId[(benefitId.LastIndexOf(':') + 1)..];
}
