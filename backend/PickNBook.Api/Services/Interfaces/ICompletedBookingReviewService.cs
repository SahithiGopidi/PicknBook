using System;
using System.Threading;
using System.Threading.Tasks;
using PickNBook.Api.Models.DTOs;

namespace PickNBook.Api.Services.Interfaces
{
    public interface ICompletedBookingReviewService
    {
        Task<int> DispatchCompletedTripReviewNotificationsAsync(
            DateTime utcNow,
            CancellationToken cancellationToken = default);

        Task<BookingReviewStatusResponseDto> GetBookingReviewEligibilityAsync(
            int userId,
            string? bookingType,
            string? bookingReference,
            DateTime utcNow,
            CancellationToken cancellationToken = default);

        Task MarkReviewPromptNotificationsReadAsync(
            int userId,
            string bookingType,
            string bookingReference,
            CancellationToken cancellationToken = default);

        string? NormalizeBookingType(string? rawType);
    }
}
