using System.ComponentModel.DataAnnotations;

namespace DinoSplicer.Api.Models;

public record PromoteJobOutputRequest(
    [Required] string JobType,
    Guid Id
);
