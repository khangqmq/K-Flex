using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;

namespace Netflix.Api.Contracts.Identity;

public sealed class RegisterRequest : IValidatableObject
{
    private string _profileName = string.Empty;

    [Required]
    [EmailAddress]
    [StringLength(254)]
    public string Email { get; init; } = string.Empty;

    [Required]
    [StringLength(128, MinimumLength = 12)]
    public string Password { get; init; } = string.Empty;

    [Required]
    public string ProfileName
    {
        get => _profileName;
        init => _profileName = value?.Trim() ?? string.Empty;
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (ProfileName.EnumerateRunes().Count() > 60)
        {
            yield return new ValidationResult(
                "Profile name must be 60 characters or fewer.",
                new[] { nameof(ProfileName) });
        }
    }
}
