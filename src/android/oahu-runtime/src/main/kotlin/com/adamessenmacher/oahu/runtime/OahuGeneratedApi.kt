package com.adamessenmacher.oahu.runtime

/**
 * Marks the runtime surface that generated models call: the connection and the wire reader and writer. Generated files
 * opt in with `@file:OptIn(OahuGeneratedApi::class)`. A hand-written screen uses its generated model instead. The
 * keyed-list operations, [ListOp], are not marked: a preview changes a list with them.
 */
@RequiresOptIn(
    message = "This Oahu runtime API is for generated code and may change without notice. " +
        "Use the generated model instead.",
    level = RequiresOptIn.Level.ERROR,
)
@Retention(AnnotationRetention.BINARY)
@Target(
    AnnotationTarget.CLASS,
    AnnotationTarget.FUNCTION,
    AnnotationTarget.PROPERTY,
    AnnotationTarget.CONSTRUCTOR,
    AnnotationTarget.TYPEALIAS,
)
public annotation class OahuGeneratedApi
