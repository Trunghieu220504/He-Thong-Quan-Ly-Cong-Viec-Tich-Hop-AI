using SharedKernel;
using TaskManagement.Application.Abstractions;

namespace TaskManagement.Application.Tasks;

internal static class TaskConcurrency
{
    /// <summary>
    /// Lưu thay đổi; nếu công việc vừa bị người khác sửa thì trả <see cref="ErrorType.Conflict"/> thay vì ném lỗi.
    /// Lưu thất bại là rollback cả transaction nên dòng outbox đi kèm cũng không được ghi.
    /// </summary>
    public static async Task<Result> SaveAsync(ITaskManagementUnitOfWork unitOfWork, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (TaskConcurrencyException ex)
        {
            return Result.Conflict(ex.Message);
        }
    }
}
