using System;

namespace AirAsrClient
{
    public sealed class GoogleLiveClient : IDisposable
    {
        public event Action<string> OnInterimText;
        public event Action<string> OnFinalText;
        public event Action<string> OnError;

        public GoogleLiveClient(CloudSettings settings, bool useVocab)
        {
        }

        public void Start()
        {
            Action<string> err = OnError;
            if (err != null) err("尚未實作即時轉寫（Phase 4）");
        }

        public void SendAudioChunk(byte[] pcmChunk)
        {
        }

        public void FinishAndWait()
        {
        }

        public void Dispose()
        {
        }
    }
}
