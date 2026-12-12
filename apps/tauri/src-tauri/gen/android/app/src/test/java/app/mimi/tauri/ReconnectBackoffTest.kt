package app.mimi.tauri

import kotlin.random.Random
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ReconnectBackoffTest {
  /** A Random that always returns the top of the requested range, so the jitter is deterministic. */
  private val maxRandom = object : Random() {
    override fun nextBits(bitCount: Int): Int = 0
    override fun nextLong(from: Long, until: Long): Long = until - 1
  }

  /** A Random that always returns the bottom of the requested range. */
  private val minRandom = object : Random() {
    override fun nextBits(bitCount: Int): Int = 0
    override fun nextLong(from: Long, until: Long): Long = from
  }

  @Test
  fun firstDelayIsWithinOneSecond() {
    val backoff = ReconnectBackoff(random = maxRandom)
    assertEquals(1_000L, backoff.nextDelayMs())
  }

  @Test
  fun delaysGrowExponentiallyAndStopAtTheCap() {
    val backoff = ReconnectBackoff(random = maxRandom)
    val seen = (0 until 12).map { backoff.nextDelayMs() }
    assertEquals(listOf(1_000L, 2_000L, 4_000L, 8_000L, 16_000L, 32_000L, 60_000L, 60_000L), seen.take(8))
    assertTrue(seen.all { it <= 60_000L })
  }

  @Test
  fun jitterStaysInTheLowerHalfToFullRange() {
    val backoff = ReconnectBackoff(random = minRandom)
    assertEquals(500L, backoff.nextDelayMs()) // attempt 0: half of 1000
    assertEquals(1_000L, backoff.nextDelayMs()) // attempt 1: half of 2000
    val capped = ReconnectBackoff(random = minRandom)
    repeat(10) { capped.nextDelayMs() }
    assertEquals(30_000L, capped.nextDelayMs()) // capped at 60s: never below half
  }

  @Test
  fun resetGoesBackToTheShortestDelay() {
    val backoff = ReconnectBackoff(random = maxRandom)
    repeat(8) { backoff.nextDelayMs() }
    backoff.reset()
    assertEquals(1_000L, backoff.nextDelayMs())
  }

  @Test
  fun attemptCounterNeverOverflowsTheShift() {
    val backoff = ReconnectBackoff(random = maxRandom)
    repeat(1_000) { backoff.nextDelayMs() }
    assertEquals(60_000L, backoff.nextDelayMs())
  }

  @Test
  fun anInvalidTokenIsNotRetried() {
    assertFalse(ReconnectPolicy.shouldRetry(4003))
    assertTrue(ReconnectPolicy.shouldRetry(1006))
    assertTrue(ReconnectPolicy.shouldRetry(1000))
    assertTrue(ReconnectPolicy.shouldRetry(4001))
  }
}
