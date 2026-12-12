using System;
using StackExchange.Redis;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.Commands.Shared
{
    public class SelfUpdatingValue<T> : IDisposable
    {
        public T Value { get; private set; }
        public event Action<T> OnChange;
        public event Action<T> AfterChange;
        public Func<T, bool> ShouldPreventUpdate;
        private string UserId;
        private string Key;
        private volatile bool IsDisposed = false;
        private volatile string lastReceived;
        private int generation;
        private readonly SemaphoreSlim recovery = new(1, 1);
        private Func<T> defaultValue;

        ChannelMessageQueue subTask;

        private SelfUpdatingValue(string userId, string key)
        {
            this.UserId = userId;
            this.Key = key;
        }

        public static async Task<SelfUpdatingValue<T>> Create(string userId, string key, Func<T> defaultGetter = null)
        {
            var instance = new SelfUpdatingValue<T>(userId, key) { defaultValue = defaultGetter };
            instance.subTask = await instance.Subscribe();
            if (instance.IsDisposed)
                instance.Dispose();
            return instance;
        }

        private Task<ChannelMessageQueue> Subscribe()
        {
            var next = generation + 1;
            return GetService().GetAndSubscribe<T>(UserId, Key, v => Receive(next, v), defaultValue);
        }

        internal void Receive(int source, T value)
        {
            lock (recovery)
            {
                if (IsDisposed || source < generation)
                    return;
                value ??= SettingsService.DefaultFor(defaultValue);
                var serialized = JsonConvert.SerializeObject(value);
                if (ShouldPreventUpdate?.Invoke(value) != true)
                {
                    OnChange?.Invoke(value);
                    if (IsDisposed)
                        return;
                    Value = value;
                    AfterChange?.Invoke(value);
                }
                // A suppressed own echo confirms the write. A failed refresh must leave the old subscription live.
                lastReceived = serialized;
                generation = source;
            }
        }

        public static Task<SelfUpdatingValue<T>> CreateNoUpdate(Func<T> valGet)
        {
            return Task.FromResult(CreateNoUpdate(valGet()));
        }
        public static SelfUpdatingValue<T> CreateNoUpdate(T value)
        {
            var instance = new SelfUpdatingValue<T>(null, null);
            instance.Value = value;
            return instance;
        }

        private static SettingsService GetService()
        {
            return DiHandler.ServiceProvider.GetRequiredService<SettingsService>();
        }

        public void Dispose()
        {
            IsDisposed = true;
            Interlocked.Exchange(ref subTask, null)?.Unsubscribe();
            lock (recovery)
            {
                Value = default;
                AfterChange = null;
                OnChange = null;
                ShouldPreventUpdate = null;
            }
        }

        /// <summary>
        /// Replaces the current value with a new one
        /// </summary>
        /// <param name="newValue"></param>
        /// <returns></returns>
        public async Task Update(T newValue)
        {
            if (IsDisposed)
            {
                // a disposed value was replaced, writing its stale/empty state would overwrite the current setting
                Console.WriteLine($"Ignoring update of disposed SelfUpdatingValue {UserId}/{Key}");
                return;
            }
            if (UserId == null)
            {
                ShouldPreventUpdate?.Invoke(newValue);
                OnChange?.Invoke(newValue);
                Value = newValue;
                AfterChange?.Invoke(newValue);
                return;
            }
            if (newValue == null)
                throw new ArgumentNullException(nameof(newValue));
            var expected = JsonConvert.SerializeObject(newValue);
            await GetService().UpdateSerialized(UserId, Key, expected);
            await Task.Delay(500); // allow the Redis echo to arrive
            bool Confirmed() => IsDisposed || lastReceived == expected;
            if (Confirmed())
                return;

            await recovery.WaitAsync();
            try
            {
                if (Confirmed())
                    return;
                // Another writer may have won. Subscribe and read the authoritative value, never replay the write.
                DiHandler.GetService<ILogger<SelfUpdatingValue<T>>>().LogWarning(
                    "Missing settings confirmation for {Key}, refreshing subscription", Key);
                var replacement = await Subscribe();
                Interlocked.Exchange(ref subTask, replacement)?.Unsubscribe();
                if (IsDisposed)
                    Dispose();
            }
            finally
            {
                recovery.Release();
            }
        }

        /// <summary>
        /// Updates the current value by applying the given action
        /// tires to lock the value
        /// </summary>
        public async Task Update(Action<T> update)
        {
            var current = Value;
            if (IsDisposed || current == null)
                return;
            update(current);
            await Update(current);
        }

        /// <summary>
        /// Updates the current value
        /// </summary>
        /// <returns></returns>
        public async Task Update()
        {
            await Update(Value);
        }

        public static implicit operator T(SelfUpdatingValue<T> val) => val == null ? default(T) : val.Value;
    }
}
