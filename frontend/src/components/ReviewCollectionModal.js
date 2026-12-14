import React, { useEffect, useState } from 'react';
import { X, Star, Loader, CheckCircle2 } from 'lucide-react';
import { getAuthUser } from '../services/authSession';
import {
  getBookingReviewStatus,
  submitPublicTestimonial,
} from '../services/testimonialService';
import './ReviewCollectionModal.css';

function resolveTravelerName() {
  const user = getAuthUser();
  if (user && typeof user === 'object') {
    const first = String(user.firstName || user.FirstName || '').trim();
    const last = String(user.lastName || user.LastName || '').trim();
    const full = [first, last].filter(Boolean).join(' ').trim();
    if (full) return full;

    const fallback = String(user.name || user.Name || user.fullName || user.userName || '').trim();
    if (fallback) return fallback;

    const email = String(user.email || user.Email || '').trim();
    if (email && email.includes('@')) return email.split('@')[0];
  }
  return 'Traveler';
}

function resolveDefaultRole(bookingType) {
  switch (String(bookingType || '').toLowerCase()) {
    case 'bus':
      return 'Bus Traveler';
    case 'flight':
      return 'Flight Traveler';
    case 'hotel':
      return 'Hotel Guest';
    default:
      return 'Traveler';
  }
}

const ReviewCollectionModal = ({ isOpen, onClose, tripData }) => {
  const [rating, setRating] = useState(5);
  const [hoverRating, setHoverRating] = useState(0);
  const [comment, setComment] = useState('');
  const [isSubmitting, setIsSubmitting] = useState(false);
  const [checkingStatus, setCheckingStatus] = useState(false);
  const [alreadyReviewed, setAlreadyReviewed] = useState(false);
  const [bookingSummary, setBookingSummary] = useState(null);
  const [success, setSuccess] = useState(false);
  const [error, setError] = useState(null);

  const bookingType = tripData?.bookingType || '';
  const bookingReference = tripData?.bookingReference || tripData?.id || '';

  useEffect(() => {
    if (!isOpen) return;

    setRating(5);
    setHoverRating(0);
    setComment('');
    setSuccess(false);
    setError(null);
    setAlreadyReviewed(false);
    setBookingSummary(null);

    let cancelled = false;
    if (bookingType && bookingReference) {
      setCheckingStatus(true);
      getBookingReviewStatus(bookingType, bookingReference)
        .then((res) => {
          if (cancelled) return;
          if (res?.alreadyReviewed) {
            setAlreadyReviewed(true);
          } else if (res?.eligible === false) {
            setError(res?.message || 'This booking is not eligible for review.');
          }
          if (res?.bookingSummary) {
            setBookingSummary(res.bookingSummary);
          }
        })
        .catch(() => {
          // Non-fatal: submission endpoint enforces authoritative validation
        })
        .finally(() => {
          if (!cancelled) setCheckingStatus(false);
        });
    }

    const handleKeyDown = (e) => {
      if (e.key === 'Escape') {
        onClose();
      }
    };
    window.addEventListener('keydown', handleKeyDown);
    return () => {
      cancelled = true;
      window.removeEventListener('keydown', handleKeyDown);
    };
  }, [isOpen, bookingType, bookingReference, onClose]);

  if (!isOpen) return null;

  const destinationLabel = bookingSummary?.destination || tripData?.destination || '';
  const tripSummaryLabel = bookingSummary?.title || tripData?.title || '';
  const isHotel = String(bookingType).toLowerCase() === 'hotel';

  const handleSubmit = async (e) => {
    e.preventDefault();
    const trimmedComment = comment.trim();
    if (!trimmedComment) {
      setError('Please enter a short review before submitting.');
      return;
    }

    setIsSubmitting(true);
    setError(null);

    try {
      await submitPublicTestimonial({
        Name: resolveTravelerName(),
        Role: resolveDefaultRole(bookingType),
        Rating: rating,
        Comment: trimmedComment,
        Location: destinationLabel || undefined,
        BookingType: bookingType || undefined,
        BookingReference: bookingReference || undefined,
      });

      setSuccess(true);

      if (typeof window !== 'undefined') {
        window.dispatchEvent(new Event('notificationsUpdated'));
        window.dispatchEvent(new Event('testimonialsUpdated'));
      }

      window.setTimeout(() => {
        onClose();
      }, 1800);
    } catch (err) {
      setError(err?.message || 'Failed to submit review. Please try again.');
    } finally {
      setIsSubmitting(false);
    }
  };

  if (success) {
    return (
      <div className="review-modal-overlay" role="dialog" aria-modal="true" aria-labelledby="review-modal-success-title">
        <div className="review-modal-content success-state">
          <div className="success-icon-wrap">
            <Star size={40} className="success-star-icon" fill="#f59e0b" color="#f59e0b" />
          </div>
          <h3 id="review-modal-success-title">Thank You!</h3>
          <p>Your review helps us improve and guides other travelers.</p>
        </div>
      </div>
    );
  }

  return (
    <div
      className="review-modal-overlay"
      role="dialog"
      aria-modal="true"
      aria-labelledby="review-modal-heading"
      onClick={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div className="review-modal-content">
        <button type="button" className="review-modal-close" onClick={onClose} aria-label="Close review modal">
          <X size={20} />
        </button>

        <div className="review-modal-header">
          {bookingType && (
            <div className="review-trip-badge">
              <span>{bookingType}</span>
              {bookingReference && <span>• Ref: {bookingReference}</span>}
            </div>
          )}
          <h2 id="review-modal-heading">
            {isHotel ? 'How was your stay?' : 'How was your journey?'}
          </h2>
          <p>
            {tripSummaryLabel
              ? `Tell us about your recent ${bookingType ? bookingType.toLowerCase() : 'travel'} experience (${tripSummaryLabel}).`
              : `We hope you had a great time${destinationLabel ? ` in ${destinationLabel}` : ''}. We'd love to hear about your experience with Pick&book.`}
          </p>
        </div>

        {checkingStatus ? (
          <div className="review-modal-loading">
            <Loader size={24} className="spin-icon" />
            <span>Checking booking details...</span>
          </div>
        ) : alreadyReviewed ? (
          <div className="review-already-submitted">
            <CheckCircle2 size={36} color="#16a34a" />
            <h3>Review Already Submitted</h3>
            <p>Thank you! You have already shared a review for this booking.</p>
            <button type="button" className="btn-submit" onClick={onClose}>
              Close
            </button>
          </div>
        ) : (
          <form onSubmit={handleSubmit} className="review-modal-form">
            <div className="rating-selector">
              {[1, 2, 3, 4, 5].map((star) => (
                <button
                  key={star}
                  type="button"
                  className={`star-btn ${(hoverRating || rating) >= star ? 'active' : ''}`}
                  onClick={() => setRating(star)}
                  onMouseEnter={() => setHoverRating(star)}
                  onMouseLeave={() => setHoverRating(0)}
                  aria-label={`Rate ${star} out of 5 stars`}
                >
                  <Star size={32} fill={(hoverRating || rating) >= star ? '#f59e0b' : 'transparent'} stroke={(hoverRating || rating) >= star ? '#f59e0b' : '#cbd5e1'} />
                </button>
              ))}
            </div>

            <div className="rating-label">
              {rating === 1 && 'Terrible'}
              {rating === 2 && 'Poor'}
              {rating === 3 && 'Average'}
              {rating === 4 && 'Very Good'}
              {rating === 5 && 'Excellent'}
            </div>

            <div className="form-group">
              <label htmlFor="review-comment">Share your experience</label>
              <textarea
                id="review-comment"
                rows={4}
                required
                placeholder="What did you like? What can we improve?"
                value={comment}
                onChange={(e) => setComment(e.target.value)}
              />
            </div>

            {error && <div className="review-error" role="alert">{error}</div>}

            <div className="review-modal-actions">
              <button type="button" className="btn-skip" onClick={onClose}>
                Skip for now
              </button>
              <button type="submit" className="btn-submit" disabled={isSubmitting}>
                {isSubmitting ? <Loader size={18} className="spin-icon spin" /> : 'Submit Review'}
              </button>
            </div>
          </form>
        )}
      </div>
    </div>
  );
};

export default ReviewCollectionModal;
