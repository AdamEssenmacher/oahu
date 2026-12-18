package com.example.seambench

/** What the run does to the processor it is on, apart from the calls it measures. */
internal object Processor {
    private var spun = 1L

    /**
     * Keeps the processor busy for a fifth of a second, allocating nothing. While C# collects, the UI thread waits and
     * the phone slows its processor, and it takes the processor longer to come back to speed than a block of short
     * calls lasts. A block that started right after a collection would time the slowed processor.
     */
    fun spin() {
        val end = System.nanoTime() + 200_000_000
        var value = spun
        while (System.nanoTime() < end) {
            repeat(1000) { value = value * 6364136223846793005L + 1442695040888963407L }
        }
        spun = value
    }
}
