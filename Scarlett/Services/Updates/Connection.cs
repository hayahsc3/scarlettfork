using Windows.Networking.Connectivity;

namespace Scarlett.Services.Updates
{
    /// <summary>What an update has to know of the connection.</summary>
    internal static class Connection
    {
        /// <summary>Paid by use, near its limit or roaming; no connection counts too.</summary>
        public static bool Metered() => Cost() ?? true;

        /// <summary>The same, but false where it isn't known: for telling the player, who decides.</summary>
        public static bool KnownMetered() => Cost() ?? false;

        private static bool? Cost()
        {
            try
            {
                var cost = NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost();
                return cost == null ? null : cost.NetworkCostType is not (NetworkCostType.Unrestricted or NetworkCostType.Unknown)
                    || cost.Roaming || cost.OverDataLimit;
            }
            catch { return null; }
        }
    }
}
