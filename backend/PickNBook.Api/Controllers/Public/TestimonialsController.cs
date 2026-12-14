using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PickNBook.Api.Data;
using PickNBook.Api.Models;
using PickNBook.Api.Models.DTOs;
using PickNBook.Api.Services;
using PickNBook.Api.Services.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;

namespace PickNBook.Api.Controllers;

[Route("api/testimonials")]
public class TestimonialsController : BaseApiController
{
    private readonly AppDbContext _context;
    private readonly IFileStorageService _fileStorageService;
    private readonly ICompletedBookingReviewService _completedBookingReviewService;

    public TestimonialsController(
        AppDbContext context,
        IFileStorageService fileStorageService,
        ICompletedBookingReviewService completedBookingReviewService)
    {
        _context = context;
        _fileStorageService = fileStorageService;
        _completedBookingReviewService = completedBookingReviewService;
    }

    // =====================================
    // PUBLIC ENDPOINTS
    // =====================================

    // 1.1. Public: Get Active Testimonials
    [HttpGet("active")]
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> GetActiveTestimonials()
    {
        var settings = await _context.TestimonialSettings.AsNoTracking().FirstOrDefaultAsync();
        bool latestFirst = string.Equals(settings?.DisplayOrderMode, "Latest First", StringComparison.OrdinalIgnoreCase);

        var baseQuery = _context.Testimonials
            .Include(t => t.Category)
            .AsNoTracking()
            .Where(t => t.Status == "Active" || t.Status == "Approved" || t.Status == "Published");

        var orderedQuery = latestFirst
            ? baseQuery.OrderByDescending(t => t.CreatedAt).ThenByDescending(t => t.Id)
            : baseQuery.OrderBy(t => t.DisplayOrder).ThenByDescending(t => t.Id);

        var list = await orderedQuery
            .Select(t => new TestimonialResponseDto
            {
                Id = t.Id,
                Name = t.Name,
                Role = t.Role,
                Location = t.Location,
                Rating = t.Rating,
                Comment = t.Comment,
                Status = t.Status,
                ImageUrl = t.ImageUrl != null ? t.ImageUrl.TrimStart('/') : null,
                ImageFileName = t.ImageFileName,
                ImageStatus = t.ImageStatus,
                DisplayOrder = t.DisplayOrder,
                Featured = t.Featured,
                CreatedAt = DateTime.SpecifyKind(t.CreatedAt, DateTimeKind.Utc),
                UpdatedAt = t.UpdatedAt.HasValue ? DateTime.SpecifyKind(t.UpdatedAt.Value, DateTimeKind.Utc) : null,
                UserId = t.UserId,
                BookingType = t.BookingType,
                BookingReference = t.BookingReference,
                CategoryId = t.CategoryId,
                Category = t.Category != null ? new TestimonialCategoryResponseDto
                {
                    Id = t.Category.Id,
                    Name = t.Category.Name,
                    Description = t.Category.Description,
                    Slug = t.Category.Slug,
                    Status = t.Category.Status,
                    CreatedAt = DateTime.SpecifyKind(t.Category.CreatedAt, DateTimeKind.Utc),
                    UpdatedAt = t.Category.UpdatedAt.HasValue ? DateTime.SpecifyKind(t.Category.UpdatedAt.Value, DateTimeKind.Utc) : null
                } : null
            })
            .ToListAsync();

        return Ok(list);
    }

    // 1.1b Authenticated: Check Completed Booking Review Eligibility
    [HttpGet("review-status")]
    [Authorize]
    public async Task<IActionResult> GetBookingReviewStatus(
        [FromQuery] string bookingType,
        [FromQuery] string bookingReference,
        CancellationToken cancellationToken)
    {
        if (!TryGetCurrentUserId(out var userId))
        {
            return Unauthorized(new { success = false, message = "Invalid or missing user authentication token." });
        }

        var status = await _completedBookingReviewService.GetBookingReviewEligibilityAsync(
            userId,
            bookingType,
            bookingReference,
            DateTime.UtcNow,
            cancellationToken);

        return Ok(status);
    }

    // 1.2. Public / Verified Customer: Submit Testimonial
    [HttpPost]
    [AllowAnonymous]
    [Consumes("multipart/form-data", "application/json")]
    public async Task<IActionResult> SubmitTestimonial([FromForm] UpsertTestimonialRequestDto dto, CancellationToken cancellationToken = default)
    {
        if (!ModelState.IsValid) return BadRequest(ModelState);
        if (string.IsNullOrWhiteSpace(dto.Comment))
        {
            return BadRequest(new { success = false, message = "Please share a short comment about your experience." });
        }

        var settings = await _context.TestimonialSettings.FirstOrDefaultAsync(cancellationToken);
        if (settings != null && !settings.AllowUserSubmission)
        {
            return StatusCode(403, new { success = false, message = "Public testimonial submissions are currently disabled." });
        }

        bool hasBookingRef = !string.IsNullOrWhiteSpace(dto.BookingReference) || !string.IsNullOrWhiteSpace(dto.BookingType);
        int? authenticatedUserId = TryGetCurrentUserId(out var parsedUserId) ? parsedUserId : null;
        string? normalizedBookingType = null;
        string? cleanBookingRef = null;
        BookingReviewSummaryDto? verifiedSummary = null;

        if (hasBookingRef)
        {
            if (!authenticatedUserId.HasValue)
            {
                return Unauthorized(new { success = false, message = "Please sign in to submit a review for your completed booking." });
            }

            normalizedBookingType = _completedBookingReviewService.NormalizeBookingType(dto.BookingType);
            cleanBookingRef = dto.BookingReference?.Trim();

            var eligibility = await _completedBookingReviewService.GetBookingReviewEligibilityAsync(
                authenticatedUserId.Value,
                normalizedBookingType,
                cleanBookingRef,
                DateTime.UtcNow,
                cancellationToken);

            if (eligibility.AlreadyReviewed)
            {
                return Conflict(new { success = false, message = eligibility.Message ?? "You have already reviewed this booking." });
            }

            if (!eligibility.Eligible)
            {
                return BadRequest(new { success = false, message = eligibility.Message ?? "Booking is not eligible for review yet." });
            }

            verifiedSummary = eligibility.BookingSummary;
        }

        if (settings != null && !settings.AllowRating)
        {
            dto.Rating = 5; // Force a default if rating is disabled but someone submitted anyway
        }

        string? savedPath = null;
        string? fileName = null;
        if (dto.Image != null)
        {
            if (settings != null && !settings.AllowCustomerImage)
            {
                return BadRequest(new { success = false, message = "Customer image uploads are not allowed." });
            }

            savedPath = await _fileStorageService.SaveFileAsync(dto.Image, "uploads/testimonials");
            fileName = dto.Image.FileName;
        }

        var defaultCategory = normalizedBookingType switch
        {
            "Bus" => "Bus Journey",
            "Flight" => "Flight Journey",
            "Hotel" => "Hotel Stay",
            _ => settings?.DefaultCategory ?? "Hotel Stay"
        };

        long? categoryId = dto.CategoryId;
        if (!categoryId.HasValue)
        {
            var cat = await _context.TestimonialCategories
                .FirstOrDefaultAsync(c => c.Name == defaultCategory, cancellationToken);
            if (cat != null)
            {
                categoryId = cat.Id;
            }
        }

        string finalStatus = hasBookingRef ? "Active" : "Pending Review";
        if (settings != null)
        {
            finalStatus = (settings.AutoPublish || !settings.ApprovalRequired)
                ? "Active"
                : "Pending Review";
        }

        var resolvedRole = string.IsNullOrWhiteSpace(dto.Role)
            ? normalizedBookingType switch
            {
                "Bus" => "Bus Traveler",
                "Flight" => "Flight Traveler",
                "Hotel" => "Hotel Guest",
                _ => "Traveler"
            }
            : dto.Role.Trim();

        var resolvedLocation = !string.IsNullOrWhiteSpace(dto.Location)
            ? dto.Location.Trim()
            : verifiedSummary?.Destination;

        var testimonial = new Testimonial
        {
            Name = dto.Name.Trim(),
            Role = resolvedRole,
            Location = resolvedLocation,
            Rating = dto.Rating,
            Comment = dto.Comment.Trim(),
            Status = finalStatus,
            ImageUrl = savedPath,
            ImageFileName = fileName,
            ImageStatus = savedPath != null ? "uploaded" : "none",
            DisplayOrder = hasBookingRef ? 1 : 999,
            Featured = false,
            UserId = authenticatedUserId,
            BookingType = normalizedBookingType,
            BookingReference = cleanBookingRef,
            CategoryId = categoryId,
            CreatedAt = DateTime.UtcNow
        };

        _context.Testimonials.Add(testimonial);
        await _context.SaveChangesAsync(cancellationToken);

        if (authenticatedUserId.HasValue && !string.IsNullOrEmpty(normalizedBookingType) && !string.IsNullOrEmpty(cleanBookingRef))
        {
            await _completedBookingReviewService.MarkReviewPromptNotificationsReadAsync(
                authenticatedUserId.Value,
                normalizedBookingType,
                cleanBookingRef,
                cancellationToken);
        }

        return StatusCode(201, new
        {
            success = true,
            message = finalStatus == "Active" ? "Testimonial submitted and published successfully." : "Testimonial submitted and is pending review.",
            data = new { id = testimonial.Id, status = finalStatus, bookingType = normalizedBookingType, bookingReference = cleanBookingRef }
        });
    }

    private bool TryGetCurrentUserId(out int userId)
    {
        userId = 0;
        var userIdValue = User?.FindFirst(ClaimTypes.NameIdentifier)?.Value
                       ?? User?.FindFirst("sub")?.Value
                       ?? User?.FindFirst("id")?.Value;

        return int.TryParse(userIdValue, out userId) && userId > 0;
    }
}
