using System;

namespace AirAsrClient
{
    public static class CloudClient
    {
        public static CloudCache SyncSettings(string cloudUrl, string authToken, out string error)
        {
            error = "尚未實作雲端同步（Phase 4）";
            return null;
        }
    }
}
