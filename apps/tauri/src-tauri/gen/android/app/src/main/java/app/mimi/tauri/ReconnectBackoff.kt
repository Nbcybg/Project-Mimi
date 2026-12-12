package app.mimi.tauri

import kotlin.random.Random

/**
 * Reconnect delays for [NotifyService]: exponential growth with "equal jitter"
 * (half of the capped delay plus a random part) and a ceiling. Pure Kotlin so it
 * can be unit-tested without Android.
 *
 * attempt 0 -> 500..1000 ms, 1 -> 1000..2000, 2 -> 2000..4000, ... capped at [capMs].
 */
class ReconnectBackoff(
  private val baseMs: Long = 1_000L,
  private val capMs: Long = 60_000L,
  private val random: Random = Random.Default,
) {
  var attempt: Int = 0
    private set

  /** A connection opened: the next failure starts from the shortest delay again. */
  fun reset() {
    attempt = 0
  }

  /** The delay before the next try, then one step further up (never above the cap). */
  fun nextDelayMs(): Long {
    val capped = minOf(baseMs * (1L shl minOf(attempt, 16)), capMs)
    attempt = minOf(attempt + 1, 16)
    val half = capped / 2
    return half + random.nextLong(capped - half + 1)
  }
}

/** Which closes are worth another connection at all. */
object ReconnectPolicy {
  /** The core no longer accepts this token: signing in again is the person's job. */
  const val AUTH_REJECTED = 4003

  fun shouldRetry(closeCode: Int): Boolean = closeCode != AUTH_REJECTED
}
