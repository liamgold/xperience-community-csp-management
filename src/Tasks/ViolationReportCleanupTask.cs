using CMS.DataEngine;
using CMS.Scheduler;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using XperienceCommunity.CSP.Tasks;

[assembly: RegisterScheduledTask(ViolationReportCleanupTask.IDENTIFIER, typeof(ViolationReportCleanupTask))]
namespace XperienceCommunity.CSP.Tasks;

public class ViolationReportCleanupTask : IScheduledTask
{
    public const string IDENTIFIER = "XperienceCommunity.CSP.ViolationReportCleanupTask";

    internal const string TASK_NAME = "CSP.ViolationReportCleanup";

    // Each batch is its own short DELETE statement, so a large table never exceeds the SQL command timeout or holds a table lock for long
    internal const int BATCH_SIZE = 1000;

    private readonly IInfoProvider<CSPViolationReportInfo> _cspViolationReportInfoProvider;
    private readonly ILogger<ViolationReportCleanupTask> _logger;
    private readonly ContentSecurityPolicyOptions _options;

    public ViolationReportCleanupTask(
        IInfoProvider<CSPViolationReportInfo> cspViolationReportInfoProvider,
        ILogger<ViolationReportCleanupTask> logger,
        IOptions<ContentSecurityPolicyOptions>? options)
    {
        _cspViolationReportInfoProvider = cspViolationReportInfoProvider;
        _logger = logger;
        _options = options?.Value ?? new ContentSecurityPolicyOptions();
    }

    public async Task<ScheduledTaskExecutionResult> Execute(ScheduledTaskConfigurationInfo task, CancellationToken cancellationToken)
    {
        var deletedCount = 0;

        try
        {
            var dateCutOff = DateTime.UtcNow.AddDays(-_options.ViolationReportsDeletionDays);

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var reportIds = (await _cspViolationReportInfoProvider.Get()
                    .Column(nameof(CSPViolationReportInfo.CSPViolationReportID))
                    .WhereLessOrEquals(nameof(CSPViolationReportInfo.ReportedAt), dateCutOff)
                    .OrderBy(nameof(CSPViolationReportInfo.CSPViolationReportID))
                    .TopN(BATCH_SIZE)
                    .GetEnumerableTypedResultAsync(cancellationToken: cancellationToken))
                    .Select(report => report.CSPViolationReportID)
                    .ToList();

                if (reportIds.Count == 0)
                {
                    break;
                }

                _cspViolationReportInfoProvider.BulkDelete(new WhereCondition().WhereIn(nameof(CSPViolationReportInfo.CSPViolationReportID), reportIds));

                deletedCount += reportIds.Count;

                if (reportIds.Count < BATCH_SIZE)
                {
                    break;
                }
            }

            _logger.LogInformation("Deleted {DeletedCount} CSP violation reports older than {DeletionDays} days.", deletedCount, _options.ViolationReportsDeletionDays);

            return ScheduledTaskExecutionResult.Success;
        }
        catch (OperationCanceledException)
        {
            // Lets the scheduler record the task as cancelled, the batches deleted so far stay deleted
            _logger.LogInformation("Cleaning CSP violation reports was cancelled after deleting {DeletedCount} reports.", deletedCount);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Cleaning CSP violation reports failed after deleting {DeletedCount} reports.", deletedCount);

            return new ScheduledTaskExecutionResult($"An error occurred while executing the scheduled task: {ex.Message}");
        }
    }
}
