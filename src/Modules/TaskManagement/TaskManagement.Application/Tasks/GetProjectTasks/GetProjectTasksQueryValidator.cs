using FluentValidation;

namespace TaskManagement.Application.Tasks.GetProjectTasks;

public sealed class GetProjectTasksQueryValidator : AbstractValidator<GetProjectTasksQuery>
{
    public GetProjectTasksQueryValidator()
    {
        RuleFor(x => x.ProjectId).NotEmpty();
        RuleFor(x => x.UserId).NotEmpty();
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.Priority)
            .Must(p => p is null || TaskParsing.TryParsePriority(p, out _))
            .WithMessage("Priority không hợp lệ.");
        RuleFor(x => x.Search).MaximumLength(200);
        RuleFor(x => x.Label).MaximumLength(100);
        RuleFor(x => x).Must(x => x.DueFrom is null || x.DueTo is null ||
            GetProjectTasksQuery.NormalizeUtc(x.DueFrom) <= GetProjectTasksQuery.NormalizeUtc(x.DueTo))
            .WithMessage("Khoảng hạn không hợp lệ.");
        RuleFor(x => x.Status)
            .Must(s => TaskParsing.TryParseStatus(s, out _))
            .When(x => x.Status is not null)
            .WithMessage("Trạng thái không hợp lệ. Chỉ chấp nhận: Todo, InProgress, Done.");
    }
}
