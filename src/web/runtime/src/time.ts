import { MAX_DAY, MAX_INSTANT, MIN_DAY, MIN_INSTANT } from "./reader.js";

/** A calendar day, as the proleptic Gregorian calendar names it: a month from 1 to 12 and a day of the month from 1. */
export interface OahuCalendarDay {
  readonly year: number;
  readonly month: number;
  readonly day: number;
}

/**
 * The day of a contract's `day` value, which is days since 1970-01-01, in the proleptic Gregorian calendar, whose rule
 * for leap years holds for every year. Throws `RangeError` for a value that is not a day from 0001-01-01 to 9999-12-31.
 */
export function calendarDay(days: number): OahuCalendarDay {
  if (!Number.isInteger(days) || days < MIN_DAY || days > MAX_DAY) {
    throw new RangeError("A day is a whole number of days from 0001-01-01 to 9999-12-31.");
  }
  // Count from 0000-03-01, so that a leap day is the last day of its year, in eras of 400 years.
  const shifted = days + 719_468;
  const era = Math.floor(shifted / 146_097);
  const dayOfEra = shifted - era * 146_097;
  const yearOfEra = Math.floor(
    (dayOfEra - Math.floor(dayOfEra / 1_460) + Math.floor(dayOfEra / 36_524) - Math.floor(dayOfEra / 146_096)) / 365,
  );
  const dayOfYear = dayOfEra - (365 * yearOfEra + Math.floor(yearOfEra / 4) - Math.floor(yearOfEra / 100));
  const marchMonth = Math.floor((5 * dayOfYear + 2) / 153);
  const day = dayOfYear - Math.floor((153 * marchMonth + 2) / 5) + 1;
  const month = marchMonth < 10 ? marchMonth + 3 : marchMonth - 9;
  return { year: yearOfEra + era * 400 + (month <= 2 ? 1 : 0), month, day };
}

/**
 * A contract's `day` value, days since 1970-01-01, for a year, a month from 1 to 12 and a day of that month. Throws
 * `RangeError` for a date the calendar does not have, such as February 30, and for a year outside 1 through 9999.
 */
export function daysFromCalendar(year: number, month: number, day: number): number {
  if (
    !Number.isInteger(year) ||
    !Number.isInteger(month) ||
    !Number.isInteger(day) ||
    year < 1 ||
    year > 9999 ||
    month < 1 ||
    month > 12 ||
    day < 1 ||
    day > daysInMonth(year, month)
  ) {
    throw new RangeError("A day is a date of the proleptic Gregorian calendar from 0001-01-01 to 9999-12-31.");
  }
  const shiftedYear = month <= 2 ? year - 1 : year;
  const era = Math.floor(shiftedYear / 400);
  const yearOfEra = shiftedYear - era * 400;
  const dayOfYear = Math.floor((153 * (month > 2 ? month - 3 : month + 9) + 2) / 5) + day - 1;
  const dayOfEra = yearOfEra * 365 + Math.floor(yearOfEra / 4) - Math.floor(yearOfEra / 100) + dayOfYear;
  return era * 146_097 + dayOfEra - 719_468;
}

function daysInMonth(year: number, month: number): number {
  if (month === 2) return year % 4 === 0 && (year % 100 !== 0 || year % 400 === 0) ? 29 : 28;
  return month === 4 || month === 6 || month === 9 || month === 11 ? 30 : 31;
}

/**
 * A contract's instant, milliseconds since the Unix epoch, as a `Date`, which holds every millisecond of the valid
 * range exactly. Throws `RangeError` for a value outside years 0001 through 9999.
 */
export function dateFromInstant(milliseconds: bigint): Date {
  if (milliseconds < MIN_INSTANT || milliseconds > MAX_INSTANT) {
    throw new RangeError("An instant is from 0001-01-01T00:00:00Z to 9999-12-31T23:59:59.999Z.");
  }
  return new Date(Number(milliseconds));
}

/**
 * A `Date` as a contract's instant, milliseconds since the Unix epoch. Throws `RangeError` for an invalid date and
 * for one outside years 0001 through 9999, which a writer refuses.
 */
export function instantFromDate(date: Date): bigint {
  const time = date.getTime();
  if (!Number.isFinite(time)) throw new RangeError("An invalid Date is no instant.");
  const milliseconds = BigInt(time);
  if (milliseconds < MIN_INSTANT || milliseconds > MAX_INSTANT) {
    throw new RangeError("An instant is from 0001-01-01T00:00:00Z to 9999-12-31T23:59:59.999Z.");
  }
  return milliseconds;
}
