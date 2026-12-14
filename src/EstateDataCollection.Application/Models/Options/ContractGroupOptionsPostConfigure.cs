using EstateDataCollection.Domain.Schema;
using Microsoft.Extensions.Options;

namespace EstateDataCollection.Application.Models.Options;

/// <summary>
/// Normalises configured <see cref="ContractGroupOptions"/> entries once after configuration binding
/// so runtime reads never mutate shared singleton <see cref="ContractGroupProfile"/> instances.
/// </summary>
public sealed class ContractGroupOptionsPostConfigure : IPostConfigureOptions<ContractGroupOptions>
{
    public void PostConfigure(string? name, ContractGroupOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!string.IsNullOrWhiteSpace(options.DefaultGroup))
        {
            options.DefaultGroup = ContractGroupNames.Normalise(options.DefaultGroup);
        }

        if (options.Groups is not { Count: > 0 })
        {
            return;
        }

        foreach (var (key, profile) in options.Groups)
        {
            if (profile is null || string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(profile.Name))
            {
                profile.Name = ContractGroupNames.Normalise(key);
            }
        }
    }
}
