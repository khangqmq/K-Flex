using System.ComponentModel.DataAnnotations;

namespace Netflix.Api.Contracts.Identity;

public sealed class VerifyEmailRequest
{
    [Required]
    [StringLength(256)]
    public string Token { get; init; } = string.Empty;
}
