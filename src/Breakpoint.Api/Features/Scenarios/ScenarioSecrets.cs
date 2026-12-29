using System.Security.Cryptography;
using System.Text.Json;
using Breakpoint.Contracts.Scenarios;
using Microsoft.AspNetCore.DataProtection;

namespace Breakpoint.Api.Features.Scenarios;

/// <summary>
/// The only place secret header values are encrypted, decrypted or masked (F-18, ADR-046). Stored definitions and
/// run snapshots hold ciphertext; API answers hold nothing; plain values exist in a request and in the agent's job.
/// </summary>
public sealed class ScenarioSecrets(IDataProtectionProvider protection)
{
    private readonly IDataProtector _protector = protection.CreateProtector("Breakpoint.ScenarioHeaders.v1");

    /// <summary>The JSON to store: every secret value encrypted under a fresh or kept id.</summary>
    public string Serialize(ScenarioDefinition plain) =>
        JsonSerializer.Serialize(
            Map(plain, (_, h) => h.IsSecret
                ? h with { Value = _protector.Protect(h.Value), SecretId = h.SecretId ?? Guid.NewGuid() }
                : h with { SecretId = null }),
            ScenariosController.DefinitionJson);

    /// <summary>A stored definition for the browser: secrets are empty, with the id a save sends back to keep them.</summary>
    public static ScenarioDefinition ReadMasked(string storedJson) =>
        Map(Deserialize(storedJson), (_, h) => h.IsSecret ? h with { Value = string.Empty } : h);

    /// <summary>
    /// A stored definition with its secrets decrypted, for validation and the agent. False when one can't be read
    /// any more (the key ring was lost): the caller must refuse, never send the ciphertext.
    /// </summary>
    public bool TryReveal(string storedJson, out ScenarioDefinition plain)
    {
        var readable = true;
        plain = Map(Deserialize(storedJson), (_, h) =>
        {
            if (!h.IsSecret)
            {
                return h;
            }

            if (TryUnprotect(h.Value) is not { } value)
            {
                readable = false;
                return h with { Value = string.Empty };
            }

            return h with { Value = value, SecretId = null };
        });
        return readable;
    }

    /// <summary>
    /// Completes an incoming definition: a secret header sent without a value takes the stored one its id names.
    /// <paramref name="storedJson"/> is null when nothing may be kept (a new scenario, or its target changed).
    /// Every secret that is still missing is reported through <paramref name="addError"/>.
    /// </summary>
    public ScenarioDefinition? Resolve(ScenarioDefinition? incoming, string? storedJson, Action<string, string> addError)
    {
        ArgumentNullException.ThrowIfNull(addError);
        if (incoming is null)
        {
            return null;
        }

        var stored = storedJson is null
            ? []
            : Deserialize(storedJson).Steps.SelectMany(s => s.Headers ?? [])
                .Where(h => h is { IsSecret: true, SecretId: not null })
                .DistinctBy(h => h.SecretId)
                .ToDictionary(h => h.SecretId!.Value, h => h.Value);

        return Map(incoming, (key, h) =>
        {
            if (!h.IsSecret)
            {
                return h with { SecretId = null };
            }

            if (!string.IsNullOrEmpty(h.Value))
            {
                // A new value gets a new id: an old tab can't "keep" what was replaced here.
                return h with { SecretId = null };
            }

            if (h.SecretId is { } id && stored.TryGetValue(id, out var ciphertext) && TryUnprotect(ciphertext) is { } value)
            {
                return h with { Value = value };
            }

            addError($"{key}.value", "Enter the secret value (again, if the target changed).");
            return h with { Value = string.Empty, SecretId = null };
        });
    }

    private string? TryUnprotect(string ciphertext)
    {
        try
        {
            return _protector.Unprotect(ciphertext);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static ScenarioDefinition Deserialize(string json) =>
        JsonSerializer.Deserialize<ScenarioDefinition>(json, ScenariosController.DefinitionJson)
        ?? throw new InvalidOperationException("Stored scenario definition is null.");

    /// <summary>Applies <paramref name="change"/> to every header; tolerates the nulls an unvalidated request may hold.</summary>
    private static ScenarioDefinition Map(ScenarioDefinition definition, Func<string, StepHeader, StepHeader> change) => definition with
    {
        Steps = definition.Steps?.Select((step, i) => step is null
            ? step!
            : step with { Headers = step.Headers?.Select((h, j) => h is null ? h! : change($"steps[{i}].headers[{j}]", h)).ToList()! }).ToList()!,
    };
}
