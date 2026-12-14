using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using PickNBook.Api.Data;
using PickNBook.Api.Helpers;
using PickNBook.Api.Models;
using PickNBook.Api.Models.DTOs;
using PickNBook.Api.Services.Interfaces;

namespace PickNBook.Api.Services.Implementations
{
    public class CompletedBookingReviewService : ICompletedBookingReviewService
    {
        private const string ReviewPromptType = "ReviewPrompt";
        private const string IdempotencyPrefix = "REVIEW_PROMPT_";
        private static readonly TimeSpan NotificationLookbackWindow = TimeSpan.FromDays(7);
        private static readonly TimeSpan HotelCheckoutTimeOfDayIst = TimeSpan.FromHours(12);

        private readonly AppDbContext _context;
        private readonly IInAppNotificationService _inAppNotificationService;
        private readonly ILogger<CompletedBookingReviewService> _logger;

        public CompletedBookingReviewService(
            AppDbContext context,
            IInAppNotificationService inAppNotificationService,
            ILogger<CompletedBookingReviewService> logger)
        {
            _context = context;
            _inAppNotificationService = inAppNotificationService;
            _logger = logger;
        }

        public string? NormalizeBookingType(string? rawType)
        {
            if (string.IsNullOrWhiteSpace(rawType)) return null;

            return rawType.Trim().ToLowerInvariant() switch
            {
                "bus" or "busbooking" or "busreservation" => "Bus",
                "flight" or "flightbooking" or "flightreservation" => "Flight",
                "hotel" or "hotelbooking" or "hotelreservation" => "Hotel",
                _ => null
            };
        }

        public async Task<int> DispatchCompletedTripReviewNotificationsAsync(
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            var lookbackStartUtc = utcNow - NotificationLookbackWindow;
            var candidates = await CollectCompletedCandidatesAsync(lookbackStartUtc, utcNow, cancellationToken);
            if (candidates.Count == 0)
            {
                return 0;
            }

            var reviewedKeys = (await _context.Testimonials
                .AsNoTracking()
                .Where(t => t.BookingType != null && t.BookingReference != null)
                .Select(t => new { t.BookingType, t.BookingReference })
                .ToListAsync(cancellationToken))
                .Select(t => BuildBookingKey(t.BookingType!, t.BookingReference!))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var existingPromptKeys = (await _context.InAppNotifications
                .AsNoTracking()
                .Where(n => n.IdempotencyKey != null && n.IdempotencyKey.StartsWith(IdempotencyPrefix))
                .Select(n => n.IdempotencyKey!)
                .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            int dispatchedCount = 0;
            foreach (var item in candidates)
            {
                var bookingKey = BuildBookingKey(item.BookingType, item.BookingReference);
                var idempotencyKey = BuildIdempotencyKey(item.BookingType, item.BookingReference);
                if (reviewedKeys.Contains(bookingKey) || existingPromptKeys.Contains(idempotencyKey))
                {
                    continue;
                }

                try
                {
                    var created = await _inAppNotificationService.CreateNotificationAsync(
                        type: ReviewPromptType,
                        category: item.BookingType,
                        title: item.NotificationTitle,
                        message: item.NotificationMessage,
                        severity: "Info",
                        referenceType: item.ReferenceType,
                        referenceId: item.BookingReference,
                        actionUrl: BuildActionUrl(item.BookingType, item.BookingReference, item.Destination),
                        idempotencyKey: idempotencyKey,
                        targetUserId: item.UserId.ToString(),
                        cancellationToken: cancellationToken);

                    if (created != null)
                    {
                        existingPromptKeys.Add(idempotencyKey);
                        dispatchedCount++;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Failed to dispatch completed-trip review notification for {BookingType} {BookingReference}.",
                        item.BookingType,
                        item.BookingReference);
                }
            }

            return dispatchedCount;
        }

        public async Task<BookingReviewStatusResponseDto> GetBookingReviewEligibilityAsync(
            int userId,
            string? bookingType,
            string? bookingReference,
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            var normalizedType = NormalizeBookingType(bookingType);
            var cleanRef = bookingReference?.Trim();

            if (string.IsNullOrEmpty(normalizedType) || string.IsNullOrEmpty(cleanRef))
            {
                return new BookingReviewStatusResponseDto
                {
                    Eligible = false,
                    AlreadyReviewed = false,
                    Message = "Valid bookingType and bookingReference are required."
                };
            }

            var existingReview = await _context.Testimonials
                .AsNoTracking()
                .AnyAsync(
                    t => t.BookingType == normalizedType && t.BookingReference == cleanRef,
                    cancellationToken);

            if (existingReview)
            {
                return new BookingReviewStatusResponseDto
                {
                    Eligible = false,
                    AlreadyReviewed = true,
                    Message = "You have already submitted a review for this booking."
                };
            }

            var candidate = await FindCompletedCandidateForUserAsync(userId, normalizedType, cleanRef, utcNow, cancellationToken);
            if (candidate == null)
            {
                return new BookingReviewStatusResponseDto
                {
                    Eligible = false,
                    AlreadyReviewed = false,
                    Message = "Booking was not found for your account or has not completed yet."
                };
            }

            return new BookingReviewStatusResponseDto
            {
                Eligible = true,
                AlreadyReviewed = false,
                BookingSummary = new BookingReviewSummaryDto
                {
                    BookingType = candidate.BookingType,
                    BookingReference = candidate.BookingReference,
                    Title = candidate.SummaryTitle,
                    Destination = candidate.Destination,
                    CompletedAtUtc = candidate.CompletedAtUtc
                }
            };
        }

        public async Task MarkReviewPromptNotificationsReadAsync(
            int userId,
            string bookingType,
            string bookingReference,
            CancellationToken cancellationToken = default)
        {
            var idempotencyKey = BuildIdempotencyKey(bookingType, bookingReference);
            var unreadRecipients = await _context.NotificationRecipients
                .Include(r => r.Notification)
                .Where(r => r.UserId == userId
                            && !r.IsRead
                            && r.Notification != null
                            && (r.Notification.IdempotencyKey == idempotencyKey
                                || (r.Notification.Type == ReviewPromptType && r.Notification.ReferenceId == bookingReference)))
                .ToListAsync(cancellationToken);

            if (unreadRecipients.Count == 0)
            {
                return;
            }

            var nowUtc = DateTime.UtcNow;
            foreach (var recipient in unreadRecipients)
            {
                recipient.IsRead = true;
                recipient.ReadAtUtc = nowUtc;
            }

            await _context.SaveChangesAsync(cancellationToken);
        }

        private async Task<List<CompletedBookingCandidate>> CollectCompletedCandidatesAsync(
            DateTime lookbackStartUtc,
            DateTime utcNow,
            CancellationToken cancellationToken)
        {
            var candidates = new List<CompletedBookingCandidate>();
            var lookbackIst = IndiaTimeHelper.ToIst(lookbackStartUtc);
            var nowIst = IndiaTimeHelper.ToIst(utcNow);

            // 1. Bus: strictly BusReservation.DroppingPointTime (stored in IST; no fallback to BusBooking.ArrivalTime)
            var busBookings = await _context.BusReservations
                .AsNoTracking()
                .Include(r => r.BusBooking)
                .Where(r => r.CancelledAtUtc == null
                            && r.DroppingPointTime != null
                            && r.DroppingPointTime >= lookbackIst
                            && r.DroppingPointTime <= nowIst
                            && !string.IsNullOrWhiteSpace(r.UserId)
                            && !string.IsNullOrWhiteSpace(r.BookingReference))
                .ToListAsync(cancellationToken);

            foreach (var bus in busBookings)
            {
                if (!IsConfirmedStatus(bus.Status) || !int.TryParse(bus.UserId, out int userId) || userId <= 0)
                    continue;

                var candidate = BuildBusCandidate(bus, userId, utcNow);
                if (candidate != null)
                    candidates.Add(candidate);
            }

            // 2. Flight: strictly FlightReservationSegment.ArrivalTime (stored in UTC; no fallback to FlightReservation.ArrivalTime)
            var flightBookings = await _context.FlightReservations
                .AsNoTracking()
                .Include(r => r.Segments)
                .Where(r => r.CancelledAtUtc == null
                            && r.Segments.Any()
                            && !string.IsNullOrWhiteSpace(r.UserId)
                            && !string.IsNullOrWhiteSpace(r.BookingReference)
                            && r.Segments.Max(s => s.ArrivalTime) >= lookbackStartUtc
                            && r.Segments.Max(s => s.ArrivalTime) <= utcNow)
                .ToListAsync(cancellationToken);

            foreach (var flight in flightBookings)
            {
                if (!IsConfirmedStatus(flight.Status) || !int.TryParse(flight.UserId, out int userId) || userId <= 0)
                    continue;

                var candidate = BuildFlightCandidate(flight, userId, utcNow);
                if (candidate != null)
                    candidates.Add(candidate);
            }

            // 3. Hotel: CheckOutDate (calendar date in IST, evaluated at 12:00 PM IST checkout)
            var lookbackDateIst = lookbackIst.Date;
            var todayDateIst = nowIst.Date;
            var hotelBookings = await _context.HotelReservations
                .AsNoTracking()
                .Where(r => r.CancelledAt == null
                            && r.CheckOutDate != default
                            && r.CheckOutDate.Date >= lookbackDateIst
                            && r.CheckOutDate.Date <= todayDateIst
                            && !string.IsNullOrWhiteSpace(r.UserId)
                            && !string.IsNullOrWhiteSpace(r.BookingReference))
                .ToListAsync(cancellationToken);

            foreach (var hotel in hotelBookings)
            {
                if (!IsConfirmedStatus(hotel.Status) || !int.TryParse(hotel.UserId, out int userId) || userId <= 0)
                    continue;

                var candidate = BuildHotelCandidate(hotel, userId, utcNow);
                if (candidate != null && candidate.CompletedAtUtc >= lookbackStartUtc)
                    candidates.Add(candidate);
            }

            return candidates;
        }

        private async Task<CompletedBookingCandidate?> FindCompletedCandidateForUserAsync(
            int userId,
            string normalizedType,
            string bookingReference,
            DateTime utcNow,
            CancellationToken cancellationToken)
        {
            var userIdStr = userId.ToString();

            if (normalizedType == "Bus")
            {
                var bus = await _context.BusReservations
                    .AsNoTracking()
                    .Include(r => r.BusBooking)
                    .FirstOrDefaultAsync(
                        r => r.BookingReference == bookingReference && r.UserId == userIdStr && r.CancelledAtUtc == null,
                        cancellationToken);

                if (bus == null || !IsConfirmedStatus(bus.Status)) return null;
                return BuildBusCandidate(bus, userId, utcNow);
            }

            if (normalizedType == "Flight")
            {
                var flight = await _context.FlightReservations
                    .AsNoTracking()
                    .Include(r => r.Segments)
                    .FirstOrDefaultAsync(
                        r => r.BookingReference == bookingReference && r.UserId == userIdStr && r.CancelledAtUtc == null,
                        cancellationToken);

                if (flight == null || !IsConfirmedStatus(flight.Status)) return null;
                return BuildFlightCandidate(flight, userId, utcNow);
            }

            if (normalizedType == "Hotel")
            {
                var hotel = await _context.HotelReservations
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        r => r.BookingReference == bookingReference && r.UserId == userIdStr && r.CancelledAt == null,
                        cancellationToken);

                if (hotel == null || !IsConfirmedStatus(hotel.Status)) return null;
                return BuildHotelCandidate(hotel, userId, utcNow);
            }

            return null;
        }

        private static CompletedBookingCandidate? BuildBusCandidate(BusReservation bus, int userId, DateTime utcNow)
        {
            if (!bus.DroppingPointTime.HasValue || bus.DroppingPointTime.Value == default)
                return null;

            var completedAtUtc = IndiaTimeHelper.ToUtcFromIst(bus.DroppingPointTime.Value);
            if (completedAtUtc > utcNow)
                return null;

            var fromCity = bus.BusBooking?.FromCity?.Trim();
            var toCity = !string.IsNullOrWhiteSpace(bus.BusBooking?.ToCity)
                ? bus.BusBooking!.ToCity.Trim()
                : bus.DroppingPointName?.Trim();

            var route = !string.IsNullOrWhiteSpace(fromCity) && !string.IsNullOrWhiteSpace(toCity)
                ? $"{fromCity} to {toCity}"
                : (!string.IsNullOrWhiteSpace(toCity) ? toCity : bus.BookingReference);

            return new CompletedBookingCandidate(
                UserId: userId,
                BookingType: "Bus",
                ReferenceType: "BusReservation",
                BookingReference: bus.BookingReference,
                Destination: toCity,
                SummaryTitle: route,
                NotificationTitle: "How was your bus journey?",
                NotificationMessage: $"Your bus trip ({route}, Ref: {bus.BookingReference}) is complete. Share a quick review!",
                CompletedAtUtc: completedAtUtc);
        }

        private static CompletedBookingCandidate? BuildFlightCandidate(FlightReservation flight, int userId, DateTime utcNow)
        {
            if (flight.Segments == null || flight.Segments.Count == 0)
                return null;

            var finalSegment = flight.Segments
                .Where(s => s.ArrivalTime != default)
                .OrderByDescending(s => s.ArrivalTime)
                .FirstOrDefault();

            if (finalSegment == null)
                return null;

            var completedAtUtc = DateTime.SpecifyKind(finalSegment.ArrivalTime, DateTimeKind.Utc);
            if (completedAtUtc > utcNow)
                return null;

            var fromCity = !string.IsNullOrWhiteSpace(flight.FromCity)
                ? flight.FromCity.Trim()
                : flight.Segments.OrderBy(s => s.TripIndicator).ThenBy(s => s.SegmentIndicator).First().FromCity?.Trim();
            var toCity = !string.IsNullOrWhiteSpace(flight.ToCity)
                ? flight.ToCity.Trim()
                : finalSegment.ToCity?.Trim();

            var route = !string.IsNullOrWhiteSpace(fromCity) && !string.IsNullOrWhiteSpace(toCity)
                ? $"{fromCity} to {toCity}"
                : (!string.IsNullOrWhiteSpace(toCity) ? toCity : flight.BookingReference);

            return new CompletedBookingCandidate(
                UserId: userId,
                BookingType: "Flight",
                ReferenceType: "FlightReservation",
                BookingReference: flight.BookingReference,
                Destination: toCity,
                SummaryTitle: route,
                NotificationTitle: "How was your flight?",
                NotificationMessage: $"Your flight ({route}, Ref: {flight.BookingReference}) is complete. Tap to share your review!",
                CompletedAtUtc: completedAtUtc);
        }

        private static CompletedBookingCandidate? BuildHotelCandidate(HotelReservation hotel, int userId, DateTime utcNow)
        {
            if (hotel.CheckOutDate == default)
                return null;

            var checkoutIst = hotel.CheckOutDate.Date.Add(HotelCheckoutTimeOfDayIst);
            var completedAtUtc = IndiaTimeHelper.ToUtcFromIst(checkoutIst);
            if (completedAtUtc > utcNow)
                return null;

            var hotelName = !string.IsNullOrWhiteSpace(hotel.HotelName)
                ? hotel.HotelName.Trim()
                : (!string.IsNullOrWhiteSpace(hotel.CityCode) ? hotel.CityCode.Trim() : hotel.BookingReference);

            return new CompletedBookingCandidate(
                UserId: userId,
                BookingType: "Hotel",
                ReferenceType: "HotelReservation",
                BookingReference: hotel.BookingReference,
                Destination: hotelName,
                SummaryTitle: hotelName,
                NotificationTitle: "How was your hotel stay?",
                NotificationMessage: $"Hope you enjoyed your stay at {hotelName} (Ref: {hotel.BookingReference}). Tap to share your review!",
                CompletedAtUtc: completedAtUtc);
        }

        private static bool IsConfirmedStatus(string? status)
        {
            if (string.IsNullOrWhiteSpace(status)) return false;
            var s = status.Trim();
            return s.Equals("Confirmed", StringComparison.OrdinalIgnoreCase)
                || s.Equals("Booked", StringComparison.OrdinalIgnoreCase)
                || s.Equals("Completed", StringComparison.OrdinalIgnoreCase)
                || s.Equals("Success", StringComparison.OrdinalIgnoreCase);
        }

        private static string BuildBookingKey(string bookingType, string bookingReference) =>
            $"{bookingType.Trim().ToUpperInvariant()}|{bookingReference.Trim()}";

        private static string BuildIdempotencyKey(string bookingType, string bookingReference) =>
            $"{IdempotencyPrefix}{bookingType.Trim().ToUpperInvariant()}_{bookingReference.Trim()}";

        private static string BuildActionUrl(string bookingType, string bookingReference, string? destination)
        {
            var destParam = string.IsNullOrWhiteSpace(destination)
                ? string.Empty
                : $"&destination={Uri.EscapeDataString(destination)}";
            return $"/?review=1&type={Uri.EscapeDataString(bookingType)}&ref={Uri.EscapeDataString(bookingReference)}{destParam}";
        }

        private sealed record CompletedBookingCandidate(
            int UserId,
            string BookingType,
            string ReferenceType,
            string BookingReference,
            string? Destination,
            string SummaryTitle,
            string NotificationTitle,
            string NotificationMessage,
            DateTime CompletedAtUtc);
    }
}
