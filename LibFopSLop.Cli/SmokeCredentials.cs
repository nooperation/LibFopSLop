using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Cli
{
    internal static class SmokeCredentials
    {
        private const int MaxSmokeSettingsBytes = 65_536;
        private const string ProtectedPasswordField = "protectedPassword";

        internal static string NormalizeAccountName(string username)
        {
            var name = username.Trim();
            var separator = name.IndexOfAny([' ', '.', '_']);
            if (separator < 0)
            {
                return $"{name} Resident";
            }

            return $"{name[..separator]} {name[(separator + 1)..].Trim()}";
        }

        [SupportedOSPlatform("windows")]
        internal static Task<SmokeSettingsResult> ReadSmokeProfilesAsync(bool verifyChat, bool protectOnly, CancellationToken token)
        {
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(folder))
            {
                return Task.FromResult(new SmokeSettingsResult(Error: "SmokeCredentialsMissingOrInvalid"));
            }

            var path = Path.Combine(folder, "LibFopSLop", "smoke-test.json");
            return ReadSmokeFileAsync(path, verifyChat, protectOnly, token);
        }

        [SupportedOSPlatform("windows")]
        private static async Task<SmokeSettingsResult> ReadSmokeFileAsync(string path, bool verifyChat, bool protectOnly, CancellationToken token)
        {
            var bytes = new byte[MaxSmokeSettingsBytes + 1];
            var migrated = false;
            try
            {
                await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, useAsync: true);
                var length = await file.ReadAtLeastAsync(bytes, bytes.Length, false, token);
                if (length == 0 || length > MaxSmokeSettingsBytes)
                {
                    return new SmokeSettingsResult(Error: "SmokeCredentialsMissingOrInvalid");
                }

                var offset = bytes.AsSpan(0, length).StartsWith("\uFEFF"u8) ? 3 : 0;
                using var document = JsonDocument.Parse(bytes.AsMemory(offset, length - offset), new JsonDocumentOptions { AllowTrailingCommas = true });
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || root.EnumerateObject().Count(property => property.NameEquals("clients")) != 1
                    || root.GetProperty("clients") is not { ValueKind: JsonValueKind.Array } clients)
                {
                    return new SmokeSettingsResult(Error: "SmokeCredentialsMissingOrInvalid");
                }

                var protectedPasswords = new Dictionary<int, byte[]>();
                var index = 0;
                foreach (var client in clients.EnumerateArray())
                {
                    if (client.ValueKind == JsonValueKind.Object)
                    {
                        var plaintextFields = client.EnumerateObject().Count(property => property.NameEquals("password"));
                        var protectedFields = client.EnumerateObject().Count(property => property.NameEquals(ProtectedPasswordField));
                        if (plaintextFields > 1 || protectedFields > 1 || (plaintextFields > 0 && protectedFields > 0))
                        {
                            return new SmokeSettingsResult(Error: "SmokeCredentialFieldsConflict");
                        }

                        if (client.TryGetProperty("password", out var password) && password.ValueKind == JsonValueKind.String && !password.ValueEquals(ReadOnlySpan<byte>.Empty))
                        {
                            protectedPasswords.Add(index, ProtectPassword(password));
                        }
                    }

                    index++;
                }

                if (protectedPasswords.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        ReplaceSmokeFile(path, root, protectedPasswords);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
                    {
                        return new SmokeSettingsResult(Error: "SmokeCredentialRewriteFailed");
                    }

                    migrated = true;
                }

                if (protectOnly)
                {
                    return new SmokeSettingsResult(Migrated: migrated);
                }

                var simulators = ReadSmokeSimulators(root);
                var clientCount = clients.GetArrayLength();
                if (clientCount == 0)
                {
                    return new SmokeSettingsResult(Migrated: migrated);
                }

                var first = ReadSmokeProfile(clients[0], 0, verifyChat, protectedPasswords);
                if (verifyChat && clientCount > 1)
                {
                    var second = ReadSmokeProfile(clients[1], 1, true, protectedPasswords);
                    return new SmokeSettingsResult(first, second, migrated, Simulators: simulators);
                }

                return new SmokeSettingsResult(first, Migrated: migrated, Simulators: simulators);
            }
            catch (CryptographicException)
            {
                return new SmokeSettingsResult(Migrated: migrated, Error: "SmokeCredentialProtectionFailed");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or JsonException or GridException)
            {
                return new SmokeSettingsResult(Migrated: migrated, Error: "SmokeCredentialsMissingOrInvalid");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }

        [SupportedOSPlatform("windows")]
        private static byte[] ProtectPassword(JsonElement password)
        {
            var raw = JsonMarshal.GetRawUtf8Value(password);
            var clear = new byte[raw.Length];
            try
            {
                var reader = new Utf8JsonReader(raw);
                if (!reader.Read())
                {
                    throw new JsonException();
                }

                var length = CopyPassword(ref reader, clear);
                var credential = LoginCredential.FromUtf8Password(clear.AsSpan(0, length));
                var digest = credential.ExportDigest();
                try
                {
                    return ProtectedData.Protect(digest, optionalEntropy: null, DataProtectionScope.CurrentUser);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(digest);
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clear);
            }
        }

        private static int CopyPassword(ref Utf8JsonReader reader, Span<byte> destination)
        {
            try
            {
                return reader.CopyString(destination);
            }
            catch (InvalidOperationException)
            {
                throw new JsonException();
            }
        }

        private static void ReplaceSmokeFile(string path, JsonElement root, Dictionary<int, byte[]> protectedPasswords)
        {
            var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using var writer = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true });
                    writer.WriteStartObject();
                    foreach (var property in root.EnumerateObject())
                    {
                        if (property.NameEquals("clients"))
                        {
                            writer.WriteStartArray("clients");
                            WriteProtectedProfiles(writer, property.Value, protectedPasswords);
                            writer.WriteEndArray();
                        }
                        else
                        {
                            property.WriteTo(writer);
                        }
                    }

                    writer.WriteEndObject();
                    writer.Flush();
                    if (file.Length > MaxSmokeSettingsBytes)
                    {
                        throw new IOException();
                    }

                    file.Flush(flushToDisk: true);
                }

                File.Replace(temporaryPath, path, destinationBackupFileName: null);
            }
            finally
            {
                File.Delete(temporaryPath);
            }
        }

        private static void WriteProtectedProfiles(Utf8JsonWriter writer, JsonElement clients, Dictionary<int, byte[]> protectedPasswords)
        {
            var index = 0;
            foreach (var client in clients.EnumerateArray())
            {
                if (!protectedPasswords.TryGetValue(index++, out var protectedPassword))
                {
                    client.WriteTo(writer);
                    continue;
                }

                writer.WriteStartObject();
                foreach (var property in client.EnumerateObject())
                {
                    if (!property.NameEquals("password"))
                    {
                        property.WriteTo(writer);
                    }
                }

                writer.WriteBase64String(ProtectedPasswordField, protectedPassword);
                writer.WriteEndObject();
            }
        }

        [SupportedOSPlatform("windows")]
        private static SmokeClientProfile? ReadSmokeProfile(JsonElement client, int index, bool requireLocation,
            Dictionary<int, byte[]> migrated)
        {
            if (client.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var username = ReadString(client, "username");
            var location = ReadString(client, "location");
            if (string.IsNullOrWhiteSpace(username) || ((requireLocation || client.TryGetProperty("location", out _)) && string.IsNullOrWhiteSpace(location)))
            {
                return null;
            }

            if (!migrated.TryGetValue(index, out var encrypted)
                && (!client.TryGetProperty(ProtectedPasswordField, out var field) || field.ValueKind != JsonValueKind.String || !field.TryGetBytesFromBase64(out encrypted)))
            {
                return null;
            }

            var digest = ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.CurrentUser);
            try
            {
                return new SmokeClientProfile(username, LoginCredential.FromDigest(digest), location);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(digest);
            }
        }

        private static IReadOnlyList<SmokeSimulatorProfile> ReadSmokeSimulators(JsonElement root)
        {
            if (root.TryGetProperty("simulators", out var array) == false || array.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<SmokeSimulatorProfile>();
            }

            var simulators = new List<SmokeSimulatorProfile>();
            foreach (var entry in array.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var location = ReadString(entry, "location");
                if (string.IsNullOrWhiteSpace(location) == true)
                {
                    continue;
                }

                var neighbors = new List<string>();
                if (entry.TryGetProperty("neighbors", out var neighborArray) && neighborArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var neighbor in neighborArray.EnumerateArray())
                    {
                        if (neighbor.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(neighbor.GetString()) == false)
                        {
                            neighbors.Add(neighbor.GetString()!);
                        }
                    }
                }

                simulators.Add(new SmokeSimulatorProfile(location, ReadBool(entry, "scriptsEnabled"),
                    ReadBool(entry, "buildEnabled"), ReadBool(entry, "lowPopulation"), neighbors.AsReadOnly()));
            }

            return simulators.AsReadOnly();
        }

        private static bool ReadBool(JsonElement entry, string name)
        {
            return entry.TryGetProperty(name, out var field)
                && field.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => false,
                };
        }

        private static string? ReadString(JsonElement client, string name)
        {
            try
            {
                if (client.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String)
                {
                    return field.GetString();
                }

                return null;
            }
            catch (InvalidOperationException)
            {
                throw new JsonException();
            }
        }

        internal sealed record SmokeSettingsResult(SmokeClientProfile? First = null, SmokeClientProfile? Second = null,
            bool Migrated = false, string? Error = null,
            IReadOnlyList<SmokeSimulatorProfile>? Simulators = null);
    }

    /// <summary>One safe-to-visit simulator from the smoke configuration; neighbours are decoded region names.</summary>
    internal sealed record SmokeSimulatorProfile(string Location, bool ScriptsEnabled, bool BuildEnabled, bool LowPopulation, IReadOnlyList<string> Neighbors);

    internal sealed class SmokeClientProfile(string username, LoginCredential credential, string? location)
    {
        public string Username { get; } = username;
        public LoginCredential Credential { get; } = credential;
        public string? Location { get; } = location;
    }
}
