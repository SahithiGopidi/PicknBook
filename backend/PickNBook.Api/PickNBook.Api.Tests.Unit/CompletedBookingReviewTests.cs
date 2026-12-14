using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using PickNBook.Api.Controllers;
using PickNBook.Api.Data;
using PickNBook.Api.Helpers;
using PickNBook.Api.Models;
using PickNBook.Api.Models.DTOs;
using PickNBook.Api.Services;
using PickNBook.Api.Services.Implementations;
using Xunit;

namespace PickNBook.Api.Tests.Unit;

public class CompletedBookingReviewTests
{
    private static AppDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"CompletedBookingReviewTests_{Guid.NewGuid()}")
            .Options;
        return new AppDbContext(options);
    }

    private static ClaimsPrincipal BuildCustomerPrincipal(int userId)
    {
        var identity = new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) },
            "TestAuth");
        return new ClaimsPrincipal(identity);
    }

    private sealed class NoOpFileStorageService : IFileStorageService
    {
        public Task<string?> SaveFileAsync(IFormFile? file, string folder) => Task.FromResult<string?>(null);
        public void DeleteFile(string? relativePath) { }
    }

    [Fact]
    public async Task DispatchNotifications_UsesStrictCompletionFieldsWithoutFallbacks_AndIsIdempotent()
    {
        await using var db = CreateDbContext();
        var notificationService = new InAppNotificationService(db, NullLogger<InAppNotificationService>.Instance);
        var reviewService = new CompletedBookingReviewService(
            db,
            notificationService,
            NullLogger<CompletedBookingReviewService>.Instance);

        var utcNow = new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc); // 15:30 IST
        var nowIst = IndiaTimeHelper.ToIst(utcNow);

        // 1) Eligible Bus: DroppingPointTime in past IST
        var busEntity1 = new BusBooking
        {
            Id = 1,
            FromCity = "Hyderabad",
            ToCity = "Bengaluru",
            DepartureTime = utcNow.AddHours(-12),
            ArrivalTime = utcNow.AddHours(-2)
        };
        // 2) Ineligible Bus: DroppingPointTime is NULL (even though BusBooking.ArrivalTime is in past -> NO fallback)
        var busEntity2 = new BusBooking
        {
            Id = 2,
            FromCity = "Pune",
            ToCity = "Mumbai",
            DepartureTime = utcNow.AddHours(-10),
            ArrivalTime = utcNow.AddHours(-4)
        };
        db.BusBookings.AddRange(busEntity1, busEntity2);

        db.BusReservations.AddRange(
            new BusReservation
            {
                Id = 1,
                BookingReference = "BUS-COMP-1",
                UserId = "101",
                BusBookingId = 1,
                Status = "Booked",
                DroppingPointTime = nowIst.AddHours(-1)
            },
            new BusReservation
            {
                Id = 2,
                BookingReference = "BUS-NULL-DP-2",
                UserId = "101",
                BusBookingId = 2,
                Status = "Booked",
                DroppingPointTime = null
            },
            new BusReservation
            {
                Id = 3,
                BookingReference = "BUS-CANCELLED-3",
                UserId = "101",
                BusBookingId = 1,
                Status = "Cancelled",
                CancelledAtUtc = utcNow.AddHours(-3),
                DroppingPointTime = nowIst.AddHours(-1)
            });

        // 3) Eligible Flight: Segment ArrivalTime in past UTC
        // 4) Ineligible Flight: Segments empty (even though FlightReservation.ArrivalTime is in past -> NO fallback)
        db.FlightReservations.AddRange(
            new FlightReservation
            {
                Id = 10,
                BookingReference = "FLT-COMP-1",
                UserId = "101",
                FromCity = "DEL",
                ToCity = "BOM",
                Status = "Confirmed",
                DepartureTime = utcNow.AddHours(-5),
                ArrivalTime = utcNow.AddHours(-2),
                Segments = new List<FlightReservationSegment>
                {
                    new()
                    {
                        Id = 100,
                        FromCity = "DEL",
                        ToCity = "BOM",
                        DepartureTime = utcNow.AddHours(-5),
                        ArrivalTime = utcNow.AddHours(-2)
                    }
                }
            },
            new FlightReservation
            {
                Id = 11,
                BookingReference = "FLT-NOSEG-2",
                UserId = "101",
                FromCity = "BLR",
                ToCity = "MAA",
                Status = "Confirmed",
                DepartureTime = utcNow.AddHours(-5),
                ArrivalTime = utcNow.AddHours(-2),
                Segments = new List<FlightReservationSegment>()
            });

        // 5) Eligible Hotel: CheckOutDate yesterday IST; Ineligible Hotel: CheckOutDate tomorrow
        db.HotelReservations.AddRange(
            new HotelReservation
            {
                Id = 20,
                BookingReference = "HTL-COMP-1",
                UserId = "101",
                HotelName = "Taj Deccan",
                CityCode = "HYD",
                Status = "Booked",
                CheckInDate = nowIst.Date.AddDays(-2),
                CheckOutDate = nowIst.Date.AddDays(-1)
            },
            new HotelReservation
            {
                Id = 21,
                BookingReference = "HTL-FUTURE-2",
                UserId = "101",
                HotelName = "Future Stay",
                CityCode = "GOA",
                Status = "Booked",
                CheckInDate = nowIst.Date,
                CheckOutDate = nowIst.Date.AddDays(1)
            });

        await db.SaveChangesAsync();

        var firstCount = await reviewService.DispatchCompletedTripReviewNotificationsAsync(utcNow);
        var secondCount = await reviewService.DispatchCompletedTripReviewNotificationsAsync(utcNow);

        Assert.Equal(3, firstCount);
        Assert.Equal(0, secondCount);

        var notifications = await db.InAppNotifications.AsNoTracking().ToListAsync();
        Assert.Equal(3, notifications.Count);
        Assert.Contains(notifications, n => n.ReferenceId == "BUS-COMP-1" && n.Category == "Bus" && n.Type == "ReviewPrompt");
        Assert.Contains(notifications, n => n.ReferenceId == "FLT-COMP-1" && n.Category == "Flight" && n.Type == "ReviewPrompt");
        Assert.Contains(notifications, n => n.ReferenceId == "HTL-COMP-1" && n.Category == "Hotel" && n.Type == "ReviewPrompt");
    }

    [Fact]
    public async Task SubmitTestimonial_ForCompletedBooking_PublishesReviewClearsBellAndRejectsDuplicate()
    {
        await using var db = CreateDbContext();
        db.TestimonialCategories.Add(new TestimonialCategory
        {
            Id = 1,
            Name = "Hotel Stay",
            Slug = "hotel-stay",
            Status = "Active"
        });
        db.TestimonialSettings.Add(new TestimonialSetting
        {
            Id = 1,
            AllowUserSubmission = true,
            AllowRating = true,
            AllowCustomerImage = true,
            AutoPublish = true,
            ApprovalRequired = false,
            DisplayOrderMode = "Latest First"
        });

        var nowIst = IndiaTimeHelper.ToIst(DateTime.UtcNow);
        db.HotelReservations.Add(new HotelReservation
        {
            Id = 50,
            BookingReference = "HTL-REVIEW-50",
            UserId = "202",
            HotelName = "ITC Kohenur",
            CityCode = "HYD",
            Status = "Confirmed",
            CheckInDate = nowIst.Date.AddDays(-3),
            CheckOutDate = nowIst.Date.AddDays(-1)
        });
        await db.SaveChangesAsync();

        var notificationService = new InAppNotificationService(db, NullLogger<InAppNotificationService>.Instance);
        var reviewService = new CompletedBookingReviewService(
            db,
            notificationService,
            NullLogger<CompletedBookingReviewService>.Instance);

        await reviewService.DispatchCompletedTripReviewNotificationsAsync(DateTime.UtcNow);

        var controller = new TestimonialsController(db, new NoOpFileStorageService(), reviewService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = BuildCustomerPrincipal(202) }
            }
        };

        // 1. Check eligibility before submit
        var statusBefore = Assert.IsType<OkObjectResult>(
            await controller.GetBookingReviewStatus("Hotel", "HTL-REVIEW-50", default));
        var dtoBefore = Assert.IsType<BookingReviewStatusResponseDto>(statusBefore.Value);
        Assert.True(dtoBefore.Eligible);
        Assert.False(dtoBefore.AlreadyReviewed);

        // 2. Submit review
        var submitResult = await controller.SubmitTestimonial(new UpsertTestimonialRequestDto
        {
            Name = "Naveen",
            Role = "Hotel Guest",
            Rating = 5,
            Comment = "Great stay and smooth check-in!",
            BookingType = "Hotel",
            BookingReference = "HTL-REVIEW-50"
        });
        var created = Assert.IsType<ObjectResult>(submitResult);
        Assert.Equal(201, created.StatusCode);

        // 3. Bell notification should now be marked as read
        var unread = await notificationService.GetUnreadCountAsync(202, "User");
        Assert.Equal(0, unread.UnreadCount);

        // 4. Duplicate submission should be rejected with 409 Conflict
        var dupResult = await controller.SubmitTestimonial(new UpsertTestimonialRequestDto
        {
            Name = "Naveen",
            Rating = 4,
            Comment = "Trying duplicate",
            BookingType = "Hotel",
            BookingReference = "HTL-REVIEW-50"
        });
        Assert.IsType<ConflictObjectResult>(dupResult);

        // 5. Public active testimonials should include the newly submitted review
        var activeResult = Assert.IsType<OkObjectResult>(await controller.GetActiveTestimonials());
        var activeList = Assert.IsType<List<TestimonialResponseDto>>(activeResult.Value);
        Assert.Single(activeList);
        Assert.Equal("Naveen", activeList[0].Name);
        Assert.Equal("HTL-REVIEW-50", activeList[0].BookingReference);
    }
}
