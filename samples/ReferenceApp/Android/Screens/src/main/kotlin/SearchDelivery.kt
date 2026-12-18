package com.adamessenmacher.referenceapp

import android.util.Log
import androidx.activity.compose.LocalActivity
import androidx.compose.foundation.text.input.InputTransformation
import androidx.compose.runtime.Composable

// Only the acceptance launcher opts in. Report the synthetic test alphabet and
// agreement with the uppercase policy, never the field contents or other inputs.
@Composable
internal fun InputTransformation.observeDelivery(
    tag: String,
    alphabet: String,
    managed: () -> String,
): InputTransformation {
    if (LocalActivity.current?.intent?.getBooleanExtra("oahu.checkSearch", false) != true) return this
    val settlement = this
    return InputTransformation {
        val before = originalText.toString()
        val proposal = asCharSequence().toString()
        with(settlement) { transformInput() }
        if (proposal != before) {
            val append = proposal.removePrefix(before)
            val keys = if (proposal.startsWith(before) && append.length in 1..3 &&
                append.all { it in alphabet }) append.replace('\n', '|') else "?"
            val expected = proposal.uppercase()
            val result = if (asCharSequence().toString() == expected && managed() == expected) "ok" else "wrong"
            Log.i(tag, "edit $keys $result")
        }
    }
}
