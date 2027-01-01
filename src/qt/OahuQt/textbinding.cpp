#include "textbinding.h"
#include <QCoreApplication>
#include <QInputMethodEvent>
#include <QTextBoundaryFinder>
#include <utility>

namespace Oahu {

namespace {
bool atBoundary(QTextBoundaryFinder &finder, int offset)
{
    finder.setPosition(offset);
    return finder.isAtBoundary();
}

int boundary(QTextBoundaryFinder &finder, int offset)
{
    return atBoundary(finder, offset) ? offset : qMax(0, int(finder.toPreviousBoundary()));
}

// Qt reports offsets in UTF-16. Only keep common text ending on a grapheme
// boundary in both strings, including for combining marks and joined emoji.
void replaceText(QQuickItem *field, const QString &text, const QString &value, int refusedCaret)
{
    QTextBoundaryFinder from(QTextBoundaryFinder::Grapheme, text);
    QTextBoundaryFinder to(QTextBoundaryFinder::Grapheme, value);
    int first = field->property("selectionStart").toInt();
    int last = field->property("selectionEnd").toInt();
    const int cursor = field->property("cursorPosition").toInt();
    // textEdited can precede the selection notifications for this key.
    // The cursor already reflects the keystroke at this point.
    if (first == last || (first != cursor && last != cursor) || last > text.size())
        first = last = cursor;
    const bool backwards = cursor == first;
    if (refusedCaret >= 0) {
        first = last = boundary(to, qMin(refusedCaret, int(value.size())));
    } else {
        int prefix = 0, suffix = 0;
        const int n = int(text.size()), m = int(value.size());
        while (prefix < qMin(n, m) && text[prefix] == value[prefix])
            ++prefix;
        while (prefix && (!atBoundary(from, prefix) || !atBoundary(to, prefix)))
            --prefix;
        while (suffix < qMin(n, m) - prefix && text[n - suffix - 1] == value[m - suffix - 1])
            ++suffix;
        while (suffix && (!atBoundary(from, n - suffix) || !atBoundary(to, m - suffix)))
            --suffix;

        // A caret follows inserted text. Text inserted just outside a
        // selection stays outside it, including when selected backwards.
        const auto map = [&](int offset, bool preferSuffix) {
            if (offset >= n - suffix && (preferSuffix || offset > prefix))
                return offset + m - n;
            return offset <= prefix ? offset : m - suffix;
        };
        first = boundary(from, first);
        last = boundary(from, last);
        last = map(last, first == last);
        first = map(first, true);
    }

    field->setProperty("text", value);
    if (first == last)
        field->setProperty("cursorPosition", first);
    else
        QMetaObject::invokeMethod(field, "select", Q_ARG(int, backwards ? last : first),
                                  Q_ARG(int, backwards ? first : last));
}
}

void TextBinding::setField(QQuickItem *field)
{
    if (field_ == field)
        return;
    if (field_) {
        field_->removeEventFilter(this);
        disconnect(field_, nullptr, this, nullptr);
    }
    field_ = field;
    if (field_) {
        field_->installEventFilter(this);
        connect(field_, SIGNAL(textEdited()), this, SLOT(edited()));
        // Composition can end before textEdited is emitted for the same
        // commit. Let the input event finish before restoring the model.
        connect(field_, SIGNAL(inputMethodComposingChanged()), this, SLOT(compositionChanged()), Qt::QueuedConnection);
    }
    reset();
    Q_EMIT fieldChanged();
}

void TextBinding::setValue(const QString &value)
{
    if (value_ == value)
        return;
    value_ = value;
    if (!proposing_ && composing())
        superseded_ = true;
    show();
    Q_EMIT valueChanged();
}

void TextBinding::setIdentity(const QString &identity)
{
    if (identity_ == identity)
        return;
    identity_ = identity;
    reset();
    Q_EMIT identityChanged();
}

bool TextBinding::composing() const
{
    return field_ && field_->property("inputMethodComposing").toBool();
}

void TextBinding::reset()
{
    before_ = -1;
    superseded_ = false;
    if (!field_)
        return;
    // A reused ListView delegate must not carry a composition, selection
    // or undo history to the next key, even if both rows have equal text.
    resetting_ = true;
    if (composing()) {
        QInputMethodEvent cancel;
        QCoreApplication::sendEvent(field_, &cancel);
    }
    field_->setProperty("text", QString());
    field_->setProperty("text", value_);
    field_->setProperty("cursorPosition", int(value_.size()));
    resetting_ = false;
}

bool TextBinding::eventFilter(QObject *, QEvent *event)
{
    if (event->type() == QEvent::KeyPress || event->type() == QEvent::InputMethod) {
        // A second input event can arrive before the queued end of the
        // previous composition. Settle the field before applying that key.
        if (superseded_ && !composing())
            compositionChanged();
        before_ = field_->property("selectionEnd").toInt();
    }
    return false;
}

void TextBinding::show(int refusedCaret)
{
    if (!field_ || resetting_ || proposing_ || composing())
        return;
    const auto text = field_->property("text").toString();
    if (text != value_)
        replaceText(field_, text, value_, refusedCaret);
}

void TextBinding::compositionChanged()
{
    if (!composing()) {
        superseded_ = false;
        show();
    }
}

void TextBinding::edited()
{
    if (!field_ || proposing_ || resetting_)
        return;
    const auto text = field_->property("text").toString();
    const auto previous = value_;
    const auto caret = std::exchange(before_, -1);
    // The text property excludes preedit. Never send a stale commit over
    // a new value delivered while the input method held the old text.
    if (!superseded_ && text != value_ && text.isValidUtf16()) {
        QPointer<TextBinding> alive(this);
        proposing_ = true;
        Q_EMIT proposed(text);
        if (!alive)
            return; // A proposal can remove the delegate.
        proposing_ = false;
    }
    // Refusal sends no notification. Reread the settled value either way.
    show(previous == value_ && !superseded_ ? caret : -1);
}

}
