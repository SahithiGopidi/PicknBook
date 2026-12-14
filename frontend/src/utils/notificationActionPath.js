function validActionPath(actionUrl) {
  return typeof actionUrl === "string" && actionUrl.startsWith("/") && !actionUrl.startsWith("//")
    ? actionUrl
    : "";
}

function normalizeBookingType(rawType) {
  const lower = String(rawType || "").trim().toLowerCase();
  if (lower.includes("bus")) return "Bus";
  if (lower.includes("flight")) return "Flight";
  if (lower.includes("hotel")) return "Hotel";
  return "";
}

export function parseReviewNotificationParams(item) {
  const actionPath = validActionPath(item?.actionUrl);
  let queryParams = null;

  if (actionPath) {
    try {
      const parsed = new URL(actionPath, "http://localhost");
      if (parsed.searchParams.get("review") === "1" || parsed.searchParams.get("ref")) {
        queryParams = parsed.searchParams;
      }
    } catch {
      // Ignore malformed action URLs
    }
  }

  const isReviewPrompt =
    String(item?.type || "").toLowerCase() === "reviewprompt" ||
    Boolean(queryParams?.get("review") === "1");

  if (!isReviewPrompt) {
    return null;
  }

  const bookingType =
    normalizeBookingType(queryParams?.get("type")) ||
    normalizeBookingType(item?.referenceType) ||
    normalizeBookingType(item?.category);

  const bookingReference =
    (queryParams?.get("ref") || item?.referenceId || "").trim();

  const destination = (queryParams?.get("destination") || "").trim();

  if (!bookingType || !bookingReference) {
    return null;
  }

  return {
    id: bookingReference,
    bookingType,
    bookingReference,
    destination,
    title: item?.title || "",
  };
}

export function getNotificationActionPath(item) {
  const actionPath = validActionPath(item?.actionUrl);
  if (!/^\/(?:bookings|payments)\/[^/]+\/?$/i.test(actionPath)) {
    return actionPath;
  }

  const bookingDetails = `${item?.title || ""} ${item?.message || ""} ${item?.type || ""}`;
  if (/\bflight\b/i.test(bookingDetails)) return "/dashboard/flight-bookings";
  if (/\bhotel\b/i.test(bookingDetails)) return "/dashboard/hotel-bookings";
  if (/\bbus\b/i.test(bookingDetails)) return "/dashboard/bus-bookings";
  return "/dashboard";
}
