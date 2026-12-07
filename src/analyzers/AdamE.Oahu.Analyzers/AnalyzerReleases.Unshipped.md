### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
OAHU001 | Contracts | Error | A contract record has an instance setter.
OAHU002 | Contracts | Error | A contract record explicitly declares an init accessor.
OAHU003 | Contracts | Error | A contract record struct must be readonly.
OAHU004 | Contracts | Error | A contract is generic, or declared in a generic type.
OAHU005 | Contracts | Error | A contract, or a type it is nested in, is not public or internal.
OAHU006 | Contracts | Error | A contract declares a nested type.
OAHU007 | Contracts | Error | A contract is partial or extends an interface.
OAHU008 | Contracts | Error | A contract declares something other than streams and methods.
OAHU009 | Contracts | Error | A stream has a setter or an init accessor, has no getter, is nullable, or returns by reference.
OAHU010 | Contracts | Error | A contract's member has a default implementation.
OAHU011 | Contracts | Error | A contract's member is not public, internal or protected internal.
OAHU012 | Contracts | Error | A contract's method returns something other than void or Task.
OAHU013 | Contracts | Error | A contract's method takes more than one value.
OAHU014 | Contracts | Error | A method's cancellation token is not its last parameter, is one of several, has a default value, or is on a void method.
OAHU015 | Contracts | Error | A contract method's parameter has a modifier.
OAHU016 | Contracts | Error | A contract method's value parameter is optional.
OAHU017 | Contracts | Error | A contract's method is generic.
OAHU018 | Contracts | Error | Two of a contract's streams and methods have equal names, ignoring letter case and underscores.
OAHU019 | Contracts | Error | A value has a type a contract value may not have.
OAHU020 | Contracts | Error | A union's case is used on its own.
OAHU021 | Contracts | Error | OahuUnit is used other than as the whole type of an events stream.
OAHU022 | Contracts | Error | Two types a contract uses have equal names, ignoring letter case and underscores.
OAHU023 | Contracts | Error | A record, a union, a union's case or an enum is generic, or declared in a generic type.
OAHU044 | Contracts | Error | A value's type has more than 8 lists, one inside another.
