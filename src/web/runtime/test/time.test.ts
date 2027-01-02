import assert from "node:assert/strict";
import { test } from "node:test";
import {
  calendarDay,
  dateFromInstant,
  daysFromCalendar,
  instantFromDate,
  MAX_DAY,
  MAX_INSTANT,
  MIN_DAY,
  MIN_INSTANT,
} from "../src/index.js";

// JavaScript's Date uses the proleptic Gregorian calendar in UTC, so it is the reference for the day arithmetic.
function reference(days: number): { year: number; month: number; day: number } {
  const date = new Date(days * 86_400_000);
  return { year: date.getUTCFullYear(), month: date.getUTCMonth() + 1, day: date.getUTCDate() };
}

test("the bounds of a day are the first day of year 1 and the last of year 9999", () => {
  assert.deepStrictEqual(calendarDay(MIN_DAY), { year: 1, month: 1, day: 1 });
  assert.deepStrictEqual(calendarDay(MAX_DAY), { year: 9999, month: 12, day: 31 });
  assert.deepStrictEqual(calendarDay(0), { year: 1970, month: 1, day: 1 });
  assert.equal(daysFromCalendar(1, 1, 1), MIN_DAY);
  assert.equal(daysFromCalendar(9999, 12, 31), MAX_DAY);
  assert.equal(daysFromCalendar(1970, 1, 1), 0);
});

test("every day of the range is the date JavaScript's calendar gives it, both ways", () => {
  for (let days = MIN_DAY; days <= MAX_DAY; days++) {
    const date = calendarDay(days);
    const expected = reference(days);
    if (date.year !== expected.year || date.month !== expected.month || date.day !== expected.day) {
      assert.deepStrictEqual(date, expected, `day ${days}`);
    }
    if (daysFromCalendar(date.year, date.month, date.day) !== days) {
      assert.equal(daysFromCalendar(date.year, date.month, date.day), days, `day ${days}`);
    }
  }
});

test("a leap day exists only in a leap year", () => {
  assert.equal(calendarDay(daysFromCalendar(2024, 2, 29)).day, 29);
  assert.equal(calendarDay(daysFromCalendar(2000, 2, 29)).day, 29);
  assert.throws(() => daysFromCalendar(1900, 2, 29), RangeError);
  assert.throws(() => daysFromCalendar(2023, 2, 29), RangeError);
});

test("a value that is no day of the range is refused", () => {
  for (const days of [MIN_DAY - 1, MAX_DAY + 1, 0.5, Number.NaN, Number.POSITIVE_INFINITY]) {
    assert.throws(() => calendarDay(days), RangeError, String(days));
  }
  for (const [year, month, day] of [
    [0, 1, 1],
    [10_000, 1, 1],
    [2024, 0, 1],
    [2024, 13, 1],
    [2024, 4, 31],
    [2024, 1, 0],
    [2024.5, 1, 1],
  ] as const) {
    assert.throws(() => daysFromCalendar(year, month, day), RangeError, `${year}-${month}-${day}`);
  }
});

test("an instant and a Date are the same millisecond across the range", () => {
  assert.equal(dateFromInstant(MIN_INSTANT).toISOString(), "0001-01-01T00:00:00.000Z");
  assert.equal(dateFromInstant(MAX_INSTANT).toISOString(), "9999-12-31T23:59:59.999Z");
  assert.equal(instantFromDate(new Date("0001-01-01T00:00:00.000Z")), MIN_INSTANT);
  assert.equal(instantFromDate(new Date("9999-12-31T23:59:59.999Z")), MAX_INSTANT);
  assert.equal(instantFromDate(new Date(0)), 0n);
  assert.equal(dateFromInstant(-1n).getTime(), -1);
});

test("an instant outside the range, or an invalid Date, is refused", () => {
  assert.throws(() => dateFromInstant(MIN_INSTANT - 1n), RangeError);
  assert.throws(() => dateFromInstant(MAX_INSTANT + 1n), RangeError);
  assert.throws(() => instantFromDate(new Date(Number.NaN)), RangeError);
  assert.throws(() => instantFromDate(new Date(Number(MAX_INSTANT) + 1)), RangeError);
  assert.throws(() => instantFromDate(new Date(Number(MIN_INSTANT) - 1)), RangeError);
});
