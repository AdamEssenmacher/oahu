/// Stores a value out of line, so that a generated record can hold its own type, directly or through other records,
/// in a nullable field: `@OahuIndirect var manager: Owner?`. A struct cannot store itself inline, and an array already
/// stores its items elsewhere, so a list field needs no wrapper.
///
/// The field reads and writes as its plain value. A copy is a value, as a struct is: setting the field on one copy
/// leaves the other unchanged. Equal, hashed and sendable as the value is.
@propertyWrapper
@frozen
public indirect enum OahuIndirect<Value> {
    case value(Value)

    @inlinable
    public init(wrappedValue: Value) {
        self = .value(wrappedValue)
    }

    @inlinable
    public var wrappedValue: Value {
        get {
            switch self {
            case .value(let value): value
            }
        }
        set {
            self = .value(newValue)
        }
    }
}

extension OahuIndirect: Equatable where Value: Equatable {}
extension OahuIndirect: Hashable where Value: Hashable {}
extension OahuIndirect: Sendable where Value: Sendable {}
