using Meziantou.Framework.Win32;

namespace GroqFlow.App.Storage;

// The Groq API key lives only in Windows Credential Manager — never on disk in
// plaintext, never in settings.json, never in logs.
public static class CredentialStore
{
    private const string Target = "GroqFlow/groq-api-key";

    public static string? ReadApiKey()
    {
        try
        {
            return CredentialManager.ReadCredential(Target)?.Password;
        }
        catch
        {
            return null;
        }
    }

    public static void WriteApiKey(string key)
    {
        CredentialManager.WriteCredential(
            applicationName: Target,
            userName: "GroqFlow",
            secret: key,
            persistence: CredentialPersistence.LocalMachine);
    }

    public static void DeleteApiKey()
    {
        try
        {
            CredentialManager.DeleteCredential(Target);
        }
        catch
        {
            // absent credential is fine
        }
    }
}
