using System;
using StackExchange.Redis;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Microsoft.Extensions.Configuration;
using Coflnet.Sky.Settings.Client.Api;
using Microsoft.Extensions.Logging;

namespace Coflnet.Sky.Commands.Shared
{
    public class SettingsService
    {
        private ConnectionMultiplexer con;
        private ISettingsApi api;
        public ConnectionMultiplexer Con => con;
        public SettingsService(IConfiguration config, ILogger<SettingsService> logger, ISettingsApi api)
        {
            var redis = config["SETTINGS_REDIS_HOST"];
            if (redis == null)
                logger.LogWarning("SETTINGS_REDIS_HOST is not set, settings updates will not be received");
            else
                con = ConnectionMultiplexer.Connect(redis);
            this.api = api;
        }

        public async Task<ChannelMessageQueue> GetAndSubscribe<T>(string userId, string key, Action<T> update, Func<T> defaultGetter = null)
        {
            for (int i = 0; i < 3; i++)
            {
                Task<ChannelMessageQueue> subTask = null;
                try
                {
                    // subscribe, get then process subscription to not loose any update
                    subTask = con?.GetSubscriber().SubscribeAsync(RedisChannel.Literal(GetSubKey(userId, key)));
                    var sub = subTask == null ? null : await subTask.ConfigureAwait(false);
                    T val = await GetCurrentValue(userId, key, defaultGetter);
                    update(val);

                    if (con == null)
                        return null;

                    sub.OnMessage(a =>
                    {
                        update(Deserialize<T>(a.Message));
                    });
                    return sub;
                }
                catch (Exception e)
                {
                    // the subscription of this attempt would stay active forever otherwise
                    UnsubscribeQuietly(subTask);
                    if (i == 2)
                        throw new Exception("Could not subscribe to setting ", e);
                    await Task.Delay(150 * (i + 1));
                }
            }
            throw new Exception("Could not subscribe to setting (should not be reached)");
        }

        /// <summary>
        /// Unsubscribes a subscription that is not going to be used, never throws
        /// </summary>
        public static void UnsubscribeQuietly(Task<ChannelMessageQueue> pending)
        {
            if (pending == null)
                return;
            pending.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully)
                    t.Result?.Unsubscribe();
            }, TaskScheduler.Default);
        }

        public async Task<T> GetCurrentValue<T>(string userId, string key, Func<T> defaultGetter)
        {
            string value = null;
            for (int i = 0; i < 3; i++)
            {
                try
                {
                    var response = await api.GetSettingWithHttpInfoAsync(userId, key);
                    if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
                        return DefaultFor(defaultGetter);
                    value = response.Data;
                }
                catch (System.Exception)
                {
                    if (i == 2)
                        throw;
                }
                if (value != null)
                    break;

                await Task.Delay(150 * (i + 1));
            }
            T val = Deserialize<T>(value);
            return val;
        }

        public static T DefaultFor<T>(Func<T> defaultGetter)
        {
            if (defaultGetter != null)
                return defaultGetter();
            else
                return default(T);
        }

        private static string GetSubKey(string userId, string key)
        {
            return userId + key;
        }

        public Task UpdateSetting<T>(string userId, string key, T data)
            => UpdateSerialized(userId, key, JsonConvert.SerializeObject(data));

        internal async Task UpdateSerialized(string userId, string key, string serialized)
        {
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    await api.UpdateSettingAsync(userId, key, JsonConvert.SerializeObject(serialized), 0, new System.Threading.CancellationTokenSource(3000).Token);
                    return;
                }
                catch (Exception e)
                {
                    await Task.Delay(500 * ((i + 1) * (i + 1)));
                    if (i > 0)
                        Console.WriteLine($"Failed to update setting {key} ({e.GetType().Name})");
                    if (i == 3)
                        throw;
                }
            }
        }

        private static T Deserialize<T>(string a)
        {
            if (string.IsNullOrEmpty(a))
                return default(T);

            if (a.StartsWith("\""))
                a = JsonConvert.DeserializeObject<string>(a);

            var settings = new JsonSerializerSettings();
            settings.Converters.Add(new NullToDefaultConverter());
            return JsonConvert.DeserializeObject<T>(a, settings);
        }

        /// <summary>
        /// Converter that returns the CLR default for non-nullable value types when the JSON token is null,
        /// preventing JsonSerializationException when a JSON property is null but the target property is a value type.
        /// </summary>
        private class NullToDefaultConverter : JsonConverter
        {
            public override bool CanWrite => false;

            public override bool CanConvert(Type objectType)
            {
                // Apply to non-nullable value types (including enums and structs)
                return objectType.IsValueType && Nullable.GetUnderlyingType(objectType) == null;
            }

            public override object ReadJson(JsonReader reader, Type objectType, object existingValue, JsonSerializer serializer)
            {
                if (reader.TokenType == JsonToken.Null)
                {
                    return Activator.CreateInstance(objectType);
                }

                // Load the token first to avoid re-entering this converter via serializer.Deserialize
                // which would otherwise cause recursive calls.
                var token = JToken.Load(reader);

                // If the token is explicitly null, return default for the value type.
                if (token.Type == JTokenType.Null)
                    return Activator.CreateInstance(objectType);

                // Convert the token to the target type WITHOUT passing the serializer
                // to prevent the converter from being applied recursively
                return token.ToObject(objectType);
            }

            public override void WriteJson(JsonWriter writer, object value, JsonSerializer serializer)
            {
                throw new NotImplementedException();
            }
        }
    }
}
