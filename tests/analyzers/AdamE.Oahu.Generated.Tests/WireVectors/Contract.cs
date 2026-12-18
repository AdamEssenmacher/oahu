using AdamE.Oahu;

namespace Vectors.Wire;

/// <summary>
/// One stream and one method for each type the wire format's vectors have a value of. The stream is named
/// <c>Send</c> and the method <c>Take</c>, then the type as it reads from the left: <c>Maybe</c> before a nullable
/// type, <c>ListOf</c> before a list's item and <c>BatchOf</c> before a keyed list's row. The no-value type and a
/// keyed list's batch are only ever sent, so they have no method. The vectors' test finds a vector's stream and method
/// by these names, and fails for a type in the file that has none here.
/// </summary>
[OahuContract]
internal interface IVectorsViewModel
{
    IOahuEvents<bool> SendBool { get; }
    IOahuEvents<int> SendInt { get; }
    IOahuEvents<long> SendLong { get; }
    IOahuEvents<double> SendDouble { get; }
    IOahuEvents<string> SendString { get; }
    IOahuEvents<DateTimeOffset> SendInstant { get; }
    IOahuEvents<TimeSpan> SendDuration { get; }
    IOahuEvents<DateOnly> SendDay { get; }
    IOahuEvents<TimeOnly> SendTime { get; }
    IOahuEvents<OahuColor> SendColor { get; }
    IOahuEvents<OahuBytes> SendBytes { get; }
    IOahuEvents<int?> SendMaybeInt { get; }
    IOahuEvents<string?> SendMaybeString { get; }
    IOahuEvents<double?> SendMaybeDouble { get; }
    IOahuEvents<bool?> SendMaybeBool { get; }
    IOahuEvents<long?> SendMaybeLong { get; }
    IOahuEvents<DateTimeOffset?> SendMaybeInstant { get; }
    IOahuEvents<TimeSpan?> SendMaybeDuration { get; }
    IOahuEvents<DateOnly?> SendMaybeDay { get; }
    IOahuEvents<TimeOnly?> SendMaybeTime { get; }
    IOahuEvents<OahuColor?> SendMaybeColor { get; }
    IOahuEvents<OahuBytes?> SendMaybeBytes { get; }
    IOahuEvents<OahuList<int>?> SendMaybeListOfInt { get; }
    IOahuEvents<OahuList<int>> SendListOfInt { get; }
    IOahuEvents<OahuList<string>> SendListOfString { get; }
    IOahuEvents<OahuList<bool>> SendListOfBool { get; }
    IOahuEvents<OahuList<double>> SendListOfDouble { get; }
    IOahuEvents<OahuList<OahuList<int>>> SendListOfListOfInt { get; }
    IOahuEvents<OahuList<string?>> SendListOfMaybeString { get; }
    IOahuEvents<OahuList<OahuList<OahuList<int>>>> SendListOfListOfListOfInt { get; }
    IOahuEvents<OahuList<int?>> SendListOfMaybeInt { get; }
    IOahuEvents<OahuList<DateTimeOffset>> SendListOfInstant { get; }
    IOahuEvents<OahuList<DateOnly>> SendListOfDay { get; }
    IOahuEvents<OahuList<TimeOnly>> SendListOfTime { get; }
    IOahuEvents<OahuList<OahuColor>> SendListOfColor { get; }
    IOahuEvents<OahuList<OahuBytes>> SendListOfBytes { get; }
    IOahuEvents<Item> SendItem { get; }
    IOahuEvents<Empty> SendEmpty { get; }
    IOahuEvents<Pair> SendPair { get; }
    IOahuEvents<Tagged> SendTagged { get; }
    IOahuEvents<Empty?> SendMaybeEmpty { get; }
    IOahuEvents<OahuList<Pair?>> SendListOfMaybePair { get; }
    IOahuEvents<OahuList<Item>> SendListOfItem { get; }
    IOahuEvents<Item?> SendMaybeItem { get; }
    IOahuEvents<Point> SendPoint { get; }
    IOahuEvents<Sampler> SendSampler { get; }
    IOahuEvents<Swatch> SendSwatch { get; }
    IOahuEvents<Schedule> SendSchedule { get; }
    IOahuEvents<Attachment> SendAttachment { get; }
    IOahuEvents<OahuUnit> SendUnit { get; }
    IOahuEvents<Priority> SendPriority { get; }
    IOahuEvents<Priority?> SendMaybePriority { get; }
    IOahuEvents<OahuList<Priority>> SendListOfPriority { get; }
    IOahuEvents<Wide> SendWide { get; }
    IOahuEvents<Solo> SendSolo { get; }
    IOahuEvents<Screen> SendScreen { get; }
    IOahuEvents<OahuList<Screen>> SendListOfScreen { get; }
    IOahuEvents<Screen?> SendMaybeScreen { get; }
    IOahuEvents<Wrapper> SendWrapper { get; }
    IOahuEvents<Row> SendRow { get; }
    IOahuEvents<Paint> SendPaint { get; }
    IOahuEvents<Payload> SendPayload { get; }
    IOahuKeyedList<TaskRow> SendBatchOfTaskRow { get; }
    IOahuKeyedList<Row> SendBatchOfRow { get; }
    IOahuEvents<Tree> SendTree { get; }
    IOahuEvents<Link> SendLink { get; }
    IOahuEvents<Marked> SendMarked { get; }
    IOahuEvents<Shape> SendShape { get; }
    IOahuEvents<Steps> SendSteps { get; }
    IOahuEvents<Node> SendNode { get; }
    IOahuEvents<Folder> SendFolder { get; }
    IOahuEvents<OahuList<Node>> SendListOfNode { get; }
    IOahuKeyedList<KeyedTree> SendBatchOfKeyedTree { get; }

    void TakeBool(bool value);
    void TakeInt(int value);
    void TakeLong(long value);
    void TakeDouble(double value);
    void TakeString(string value);
    void TakeInstant(DateTimeOffset value);
    void TakeDuration(TimeSpan value);
    void TakeDay(DateOnly value);
    void TakeTime(TimeOnly value);
    void TakeColor(OahuColor value);
    void TakeBytes(OahuBytes value);
    void TakeMaybeInt(int? value);
    void TakeMaybeString(string? value);
    void TakeMaybeDouble(double? value);
    void TakeMaybeBool(bool? value);
    void TakeMaybeLong(long? value);
    void TakeMaybeInstant(DateTimeOffset? value);
    void TakeMaybeDuration(TimeSpan? value);
    void TakeMaybeDay(DateOnly? value);
    void TakeMaybeTime(TimeOnly? value);
    void TakeMaybeColor(OahuColor? value);
    void TakeMaybeBytes(OahuBytes? value);
    void TakeMaybeListOfInt(OahuList<int>? value);
    void TakeListOfInt(OahuList<int> value);
    void TakeListOfString(OahuList<string> value);
    void TakeListOfBool(OahuList<bool> value);
    void TakeListOfDouble(OahuList<double> value);
    void TakeListOfListOfInt(OahuList<OahuList<int>> value);
    void TakeListOfMaybeString(OahuList<string?> value);
    void TakeListOfListOfListOfInt(OahuList<OahuList<OahuList<int>>> value);
    void TakeListOfMaybeInt(OahuList<int?> value);
    void TakeListOfInstant(OahuList<DateTimeOffset> value);
    void TakeListOfDay(OahuList<DateOnly> value);
    void TakeListOfTime(OahuList<TimeOnly> value);
    void TakeListOfColor(OahuList<OahuColor> value);
    void TakeListOfBytes(OahuList<OahuBytes> value);
    void TakeItem(Item value);
    void TakeEmpty(Empty value);
    void TakePair(Pair value);
    void TakeTagged(Tagged value);
    void TakeMaybeEmpty(Empty? value);
    void TakeListOfMaybePair(OahuList<Pair?> value);
    void TakeListOfItem(OahuList<Item> value);
    void TakeMaybeItem(Item? value);
    void TakePoint(Point value);
    void TakeSampler(Sampler value);
    void TakeSwatch(Swatch value);
    void TakeSchedule(Schedule value);
    void TakeAttachment(Attachment value);
    void TakePriority(Priority value);
    void TakeMaybePriority(Priority? value);
    void TakeListOfPriority(OahuList<Priority> value);
    void TakeWide(Wide value);
    void TakeSolo(Solo value);
    void TakeScreen(Screen value);
    void TakeListOfScreen(OahuList<Screen> value);
    void TakeMaybeScreen(Screen? value);
    void TakeWrapper(Wrapper value);
    void TakeRow(Row value);
    void TakePaint(Paint value);
    void TakePayload(Payload value);
    void TakeTree(Tree value);
    void TakeLink(Link value);
    void TakeMarked(Marked value);
    void TakeShape(Shape value);
    void TakeSteps(Steps value);
    void TakeNode(Node value);
    void TakeFolder(Folder value);
    void TakeListOfNode(OahuList<Node> value);
}
