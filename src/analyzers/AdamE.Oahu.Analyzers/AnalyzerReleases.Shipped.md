; First public preview 0.1.0-preview.1

## Release 0.1.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|------
OAHU001 | Contracts | Error | A contract record or union has an instance property with a set accessor.
OAHU002 | Contracts | Error | A contract record or union declares an init accessor.
OAHU003 | Contracts | Error | A contract record struct is not readonly.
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
OAHU024 | Contracts | Error | An enum, record or union a contract uses, or a type it is nested in, is not public or internal, is file-local, or is not accessible from the contract's assembly.
OAHU025 | Contracts | Error | A contract record has state outside its primary constructor, such as a stored property, a field or a field-like event, or redeclares a positional property.
OAHU026 | Contracts | Error | A contract record class declares its own copy constructor.
OAHU027 | Contracts | Error | A contract record derives from a record other than its union, a record class other than a union is not sealed, or a case does not take and pass its union's parameters unchanged, or has a parameter named like a property it inherits, or a union's constructor has a higher [OverloadResolutionPriority] than the one that takes its fields.
OAHU028 | Contracts | Error | A record suppresses the compiler's Deconstruct or marks one of its own [CompilerGenerated], a referenced record does not show its fields, or a record has no accessible constructor that takes its fields, or takes one by in or ref readonly, or one it can be built by has a higher [OverloadResolutionPriority], or a constructor of a record, union or case takes __arglist.
OAHU029 | Contracts | Error | A contract record has a required member.
OAHU030 | Contracts | Error | A union has no case, a case is not sealed, or another type in the union's assembly or the contract's derives from the union.
OAHU031 | Contracts | Error | A union's cases are in more than one declaration, or a case has more than one part.
OAHU032 | Contracts | Error | A contract enum has no member, has [Flags], or two members with one number or with equal names.
OAHU033 | Contracts | Error | Two fields of a contract record have equal names, ignoring letter case and underscores.
OAHU034 | Contracts | Error | A union a contract uses has no case that can be built.
OAHU035 | Contracts | Error | A record holds itself through record fields alone.
OAHU036 | Contracts | Error | A list's item is a record that is no bytes.
OAHU037 | Contracts | Error | A record or union that implements IOahuKeyed has no positional string Key, has a Key that accepts or may return null, implements IOahuKeyed.Key otherwise, or has a field named Id, or a keyed list's row is not such a record or union.
OAHU038 | Contracts | Error | A contract reference value lacks a nullable annotation, a written input or positional property accepts or may return null on a required value, or a decoded input disallows null on a nullable value.
OAHU039 | Contracts | Error | A name in a contract has a character other than an ASCII letter, digit or underscore.
OAHU040 | Contracts | Error | A name in a contract does not start with a letter.
OAHU041 | Contracts | Error | The name of a contract, record, union, case or enum starts with a lower-case letter.
OAHU042 | Contracts | Error | A union's case has its union's name, the name of one of its union's fields, or another case's name.
OAHU043 | Contracts | Error | Across the contracts of an assembly, two contracts have one native name, a type one contract uses has another's native name, or two types that two contracts use have one name.
OAHU044 | Contracts | Error | A value's type has more than 8 lists, one inside another.
OAHU045 | Contracts | Error | A type that a contract's rules read, written by a referenced assembly or project or by a linked module, cannot be read: its assembly is not referenced, or not in a version that declares it, or the project does not compile.
OAHU046 | Contracts | Error | A type a contract uses has no name in generated C#: under neither global:: nor an extern alias of the project's references does its name bind to it.
OAHU047 | Contracts | Error | A stream or method's wire signature in the exporter differs from the contract as built, because of a part, type, base class or alias another source generator writes, which Oahu's generator does not see; or a union case that the exporter does not write or the build does not have; or the exporter is not the one Oahu's generator writes for the contract as built.
OAHU048 | Contracts | Error | A zero-byte record requires more than 256 record constructions.
OAHU050 | Contracts | Error | Every value of a contract member exceeds the maximum wire nesting depth.
OAHU051 | Contracts | Error | A generator must see the contract and its attribute to write its exporter.
OAHU053 | Contracts | Error | A type or a namespace other than the generated exporter has a contract's exporter's full name.
OAHU054 | Contracts | Error | A call through a contract's void method runs an async void method.
OAHU055 | Contracts | Error | A project that generates native code declares a contract, which the generator does not read.
OAHU100 | Hosting | Warning | Exporter lookup inferred an unregistered class instead of a contract interface.
OAHU900 | Generator | Error | A contract has no generated exporter: the generator's error, which quotes the contract's problems.
