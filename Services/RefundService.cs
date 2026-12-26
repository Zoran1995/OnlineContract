using Microsoft.EntityFrameworkCore;
using OnlineContract.Data;
using OnlineContract.Dtos;
using OnlineContract.Helpers;
using OnlineContract.Models;

namespace OnlineContract.Services
{
    public interface IRefundService
    {
        Task<RefundResponseDto> ProcessRefundAsync(int paymentId, RefundRequestDto request, int currentUserId, string userRole, CancellationToken ct, bool bypassApproval = false);
    }

    public class RefundService : IRefundService
    {
        private readonly AppDbContext _db;
        private readonly IWspayClient _wspayClient;

        public RefundService(AppDbContext db, IWspayClient wspayClient)
        {
            _db = db;
            _wspayClient = wspayClient;
        }

        public async Task<RefundResponseDto> ProcessRefundAsync(int paymentId, RefundRequestDto request, int currentUserId, string userRole, CancellationToken ct, bool bypassApproval = false)
        {
            // Validate request: either Amount or Percentage must be provided, not both
            if (request.Amount == null && request.Percentage == null)
            {
                return new RefundResponseDto
                {
                    Success = false,
                    Message = "Either Amount or Percentage must be provided"
                };
            }

            if (request.Amount != null && request.Percentage != null)
            {
                return new RefundResponseDto
                {
                    Success = false,
                    Message = "Provide either Amount or Percentage, not both"
                };
            }

            if (request.Amount != null && request.Amount <= 0)
            {
                return new RefundResponseDto
                {
                    Success = false,
                    Message = "Amount must be greater than 0"
                };
            }

            if (request.Percentage != null && (request.Percentage <= 0 || request.Percentage > 100))
            {
                return new RefundResponseDto
                {
                    Success = false,
                    Message = "Percentage must be between 0 and 100"
                };
            }

            // Load the payment
            var payment = await _db.Payments.AsNoTracking()
                .FirstOrDefaultAsync(p => p.PaymentId == paymentId, ct);

            if (payment == null)
            {
                return new RefundResponseDto
                {
                    Success = false,
                    Message = "Payment not found"
                };
            }

            // Check that the associated contract is in Cancelled status
            var contract = await _db.Contracts.AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == payment.ContractId, ct);

            if (contract == null)
            {
                return new RefundResponseDto
                {
                    Success = false,
                    Message = "Associated contract not found"
                };
            }

            if (contract.ContractState != ContractState.Cancelled)
            {
                return new RefundResponseDto
                {
                    Success = false,
                    Message = $"Refunds are only allowed for cancelled contracts. Current status: {contract.ContractState}"
                };
            }

            // Check payment status - only allow refund for completed/succeeded payments
            if (payment.Status != "Completed" && payment.Status != "Success" && payment.Status != "Succeeded")
            {
                return new RefundResponseDto
                {
                    Success = false,
                    Message = $"Cannot refund payment with status '{payment.Status}'. Only completed payments can be refunded."
                };
            }

            // Log refund request initiation
            await LoggerHelper.LogEventAsync(_db, EventType.Information, "Refund request initiated",
                $"PaymentId={paymentId}; ContractId={contract.Id}; RequestedBy={currentUserId}; Role={userRole}; " +
                $"Amount={request.Amount?.ToString() ?? "N/A"}; Percentage={request.Percentage?.ToString() ?? "N/A"}",
                currentUserId);

            // Calculate refund amount
            decimal refundAmount;
            if (request.Amount != null)
            {
                refundAmount = request.Amount.Value;
            }
            else
            {
                refundAmount = Math.Round(payment.AmountGross * (request.Percentage!.Value / 100m), 2, MidpointRounding.AwayFromZero);
            }

            // Validate refund amount doesn't exceed payment
            if (refundAmount > payment.AmountGross)
            {
                return new RefundResponseDto
                {
                    Success = false,
                    Message = $"Refund amount ({refundAmount}) exceeds payment amount ({payment.AmountGross})"
                };
            }

            // Check if approval is needed based on amount/percentage thresholds
            // Approval rules apply to all users - managers approve, but everyone must go through the process
            // bypassApproval is used when processing a refund via approved task (to avoid infinite loop)
            bool requiresApproval = false;
            ApprovalRule? applicableRule = null;

            if (!bypassApproval)
            {
                applicableRule = await CheckApprovalRuleAsync(refundAmount, payment.AmountGross, ct);
                requiresApproval = applicableRule != null;
            }

            if (requiresApproval && applicableRule != null)
            {
                // Create approval task
                var taskId = await CreateApprovalTaskAsync(payment, refundAmount, request.Reason, currentUserId, applicableRule, ct);

                await LoggerHelper.LogEventAsync(_db, EventType.Information, "Refund approval task created",
                    $"PaymentId={paymentId}; Amount={refundAmount}; TaskId={taskId}; RuleId={applicableRule.Id}",
                    currentUserId);

                return new RefundResponseDto
                {
                    Success = true,
                    Message = "Refund request submitted for approval",
                    TaskId = taskId,
                    RefundAmount = refundAmount
                };
            }

            // Process refund directly
            var result = await ProcessRefundDirectlyAsync(payment, refundAmount, currentUserId, ct);
            return result;
        }

        private async Task<ApprovalRule?> CheckApprovalRuleAsync(decimal refundAmount, decimal originalAmount, CancellationToken ct)
        {
            int contextId = (int)ApprovalRuleContext.RefundPayment;

            var rules = await _db.ApprovalRules.AsNoTracking()
                .Where(r => r.ApprovalRuleContextId == contextId && r.IsActive && !r.IsDeleted)
                .OrderByDescending(r => r.Id)
                .ToListAsync(ct);

            var latestRule = rules.FirstOrDefault();
            if (latestRule == null) return null;

            // Check amount threshold
            if (latestRule.AmtThreshold > 0 && refundAmount >= latestRule.AmtThreshold)
            {
                return latestRule;
            }

            // Check percentage threshold
            if (latestRule.PctThreshold > 0)
            {
                var refundPercentage = (refundAmount / originalAmount) * 100m;
                if (refundPercentage >= latestRule.PctThreshold)
                {
                    return latestRule;
                }
            }

            return null;
        }

        private async Task<int> CreateApprovalTaskAsync(Payment payment, decimal refundAmount, string? reason, int currentUserId, ApprovalRule rule, CancellationToken ct)
        {
            int priorityHighId = (int)TaskPriority.High;
            int statusNotStartedId = (int)OnlineContract.Helpers.TaskStatus.NotStarted;

            var subject = $"Refund Approval - Payment #{payment.PaymentId}";

            // Idempotency: check for existing active task
            var existingTask = await _db.Tasks.AsNoTracking()
                .Where(t => t.ContractId == payment.ContractId && t.Subject == subject &&
                       (t.Status == statusNotStartedId || t.Status == (int)OnlineContract.Helpers.TaskStatus.Started))
                .FirstOrDefaultAsync(ct);

            if (existingTask != null)
            {
                return existingTask.Id;
            }

            var now = DateTime.Now;
            var comments = $"Refund request for payment #{payment.PaymentId}.\n" +
                          $"Original Amount: {payment.AmountGross} {payment.Currency}\n" +
                          $"Refund Amount: {refundAmount} {payment.Currency}\n" +
                          $"External Order: {payment.ExternalOrderId}\n";

            if (!string.IsNullOrWhiteSpace(reason))
            {
                comments += $"Reason: {reason}\n";
            }

            var task = new TaskItem
            {
                Subject = subject,
                Comments = comments,
                InputDt = now,
                AssignedToUserId = rule.TaskAssignedToId,
                InitiatedByUserId = currentUserId,
                Priority = priorityHighId,
                Status = statusNotStartedId,
                ReminderDt = now.AddDays(1),
                ContractId = payment.ContractId,
                CompletedDt = new DateTime(1900, 1, 1),
                Stamp = 0
            };

            _db.Tasks.Add(task);
            await _db.SaveChangesAsync(ct);

            return task.Id;
        }

        private async Task<RefundResponseDto> ProcessRefundDirectlyAsync(Payment payment, decimal refundAmount, int currentUserId, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(payment.TransactionId))
            {
                return new RefundResponseDto
                {
                    Success = false,
                    Message = "Payment has no transaction ID, cannot process refund"
                };
            }

            var refundResult = await _wspayClient.RefundAsync(
                payment.TransactionId,
                payment.ExternalOrderId,
                refundAmount,
                payment.Currency);

            if (!refundResult.Success)
            {
                await LoggerHelper.LogEventAsync(_db, EventType.Error, "Refund failed",
                    $"PaymentId={payment.PaymentId}; Amount={refundAmount}; Error={refundResult.Error}",
                    currentUserId);

                return new RefundResponseDto
                {
                    Success = false,
                    Message = refundResult.Error ?? "Refund processing failed"
                };
            }

            // The money has been returned, so the refund must be recorded even if the caller's request was aborted
            // meanwhile; otherwise the payment stays "Succeeded" and the same refund could be made again.
            ct = CancellationToken.None;

            // Update payment status to reflect partial/full refund
            var trackedPayment = await _db.Payments.FirstOrDefaultAsync(p => p.PaymentId == payment.PaymentId, ct);
            if (trackedPayment != null)
            {
                if (refundAmount >= payment.AmountGross)
                {
                    trackedPayment.Status = "Refunded";
                }
                else
                {
                    trackedPayment.Status = "PartiallyRefunded";
                }
                await _db.SaveChangesAsync(ct);
            }

            // Update contract: set status to Refunded, set refunded_dt, decrease amt_matched
            var trackedContract = await _db.Contracts.FirstOrDefaultAsync(c => c.Id == payment.ContractId, ct);
            if (trackedContract != null)
            {
                trackedContract.ContractState = ContractState.Refunded;
                trackedContract.RefundedDt = DateTime.Now;
                trackedContract.AmtMatched = Math.Max(0, trackedContract.AmtMatched - refundAmount);
                trackedContract.LastUpdatedDt = DateTime.Now;
                trackedContract.Stamp = trackedContract.Stamp + 1;
                await _db.SaveChangesAsync(ct);
            }

            // Add note for successful refund
            var now = DateTime.Now;
            var refundNote = new Note
            {
                ContractId = payment.ContractId,
                Subject = "Refund processed",
                Comment = $"Refund has been processed successfully.\n" +
                          $"Refunded amount: {refundAmount.ToString("0.00")} {payment.Currency}\n" +
                          $"Original payment amount: {payment.AmountGross.ToString("0.00")} {payment.Currency}\n" +
                          $"Refund Transaction ID: {refundResult.RefundTransactionId}\n" +
                          $"Payment ID: {payment.PaymentId}",
                IsMain = false,
                IsActive = true,
                IsDeleted = false,
                InputDt = now,
                InputUserId = currentUserId,
                LastModifiedById = currentUserId,
                LastUpdatedDt = now,
                Stamp = 0
            };
            _db.Notes.Add(refundNote);
            await _db.SaveChangesAsync(ct);

            await LoggerHelper.LogEventAsync(_db, EventType.Information, "Refund processed successfully",
                $"PaymentId={payment.PaymentId}; Amount={refundAmount}; RefundTxId={refundResult.RefundTransactionId}",
                currentUserId);

            return new RefundResponseDto
            {
                Success = true,
                Message = "Refund processed successfully",
                RefundTransactionId = refundResult.RefundTransactionId,
                RefundAmount = refundAmount
            };
        }
    }
}
