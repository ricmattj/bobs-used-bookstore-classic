using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;

namespace BobsBookstoreClassic.Data
{
    /// <summary>
    /// Provides a static-access wrapper around IConfiguration for services that cannot
    /// easily accept IConfiguration via dependency injection.
    /// Call <see cref="Initialize"/> once during application startup.
    /// </summary>
    public sealed class BookstoreConfiguration
    {
        private static readonly Lazy<BookstoreConfiguration> Lazy = new Lazy<BookstoreConfiguration>(() => new BookstoreConfiguration());

        private static BookstoreConfiguration Instance => Lazy.Value;

        private readonly Dictionary<string, string> _appSettings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _connectionStrings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private BookstoreConfiguration() { }

        /// <summary>
        /// Initializes the static configuration from the provided IConfiguration instance.
        /// Must be called once at startup before any GetSetting / GetConnectionString calls.
        /// </summary>
        public static void Initialize(IConfiguration configuration)
        {
            // Load app settings (handles flat and section-based keys)
            foreach (var kvp in configuration.AsEnumerable())
            {
                if (kvp.Value != null)
                {
                    Instance._appSettings[kvp.Key] = kvp.Value;
                }
            }

            // Also load flattened "Services/X" style keys from the root
            var servicesSection = configuration.GetSection("Services");
            if (servicesSection.Exists())
            {
                foreach (var child in servicesSection.GetChildren())
                {
                    Instance._appSettings[$"Services/{child.Key}"] = child.Value ?? string.Empty;
                }
            }

            var authSection = configuration.GetSection("Authentication");
            if (authSection.Exists())
            {
                foreach (var provider in authSection.GetChildren())
                {
                    foreach (var child in provider.GetChildren())
                    {
                        Instance._appSettings[$"Authentication/{provider.Key}/{child.Key}"] = child.Value ?? string.Empty;
                    }
                }
            }

            var filesSection = configuration.GetSection("Files");
            if (filesSection.Exists())
            {
                foreach (var child in filesSection.GetChildren())
                {
                    Instance._appSettings[$"Files/{child.Key}"] = child.Value ?? string.Empty;
                }
            }

            // Load connection strings
            var connStrSection = configuration.GetSection("ConnectionStrings");
            if (connStrSection.Exists())
            {
                foreach (var child in connStrSection.GetChildren())
                {
                    Instance._connectionStrings[child.Key] = child.Value ?? string.Empty;
                }
            }

            // Override with environment variables (using the same key format with / replaced by __)
            foreach (var key in new List<string>(Instance._appSettings.Keys))
            {
                var envKey = key.Replace("/", "__").Replace(":", "__");
                var envValue = Environment.GetEnvironmentVariable(envKey);
                if (envValue != null)
                {
                    Instance._appSettings[key] = envValue;
                }
            }
        }

        public static void AddSetting(string key, string value)
        {
            Instance._appSettings[key] = value;
        }

        public static string GetSetting(string key)
        {
            if (Instance._appSettings.TryGetValue(key, out var value))
                return value;

            // Try environment variable fallback
            var envKey = key.Replace("/", "__").Replace(":", "__");
            return Environment.GetEnvironmentVariable(envKey) ?? string.Empty;
        }

        public static T GetSetting<T>(string key)
        {
            var value = GetSetting(key);
            return (T)Convert.ChangeType(value, typeof(T));
        }

        public static void AddConnectionString(string key, string value)
        {
            Instance._connectionStrings[key] = value;
        }

        public static string GetConnectionString(string key)
        {
            if (Instance._connectionStrings.TryGetValue(key, out var value))
                return value;
            return string.Empty;
        }
    }
}
