using ArielEspinoza.Results;

namespace ArielEspinoza.Messenger.Handling;

internal static class ResultCombiner
{
    // Validation failures are aggregated into a ValidationError. Any other failure wins, so infrastructure errors are
    // not reported as validation errors.
    public static Result Combine(IReadOnlyCollection<Result> results)
    {
        var errors = results.Where(r => r.IsFailure).SelectMany(r => r.Errors).ToArray();

        if (errors.Length == 0)
            return Result.Success();

        var firstNonValidation = errors.FirstOrDefault(e => e.Type != ErrorType.Validation);
        if (firstNonValidation is not null)
            return firstNonValidation;

        return errors.Length == 1 ? errors[0] : errors;
    }
}