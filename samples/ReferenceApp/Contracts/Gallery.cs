using AdamE.Oahu;

namespace ReferenceApp;

[OahuContract]
public interface IGalleryViewModel
{
    IOahuState<long> CounterId { get; }
    IOahuState<long> EditingId { get; }
    IOahuState<long> PasswordFormId { get; }
    IOahuState<long> TaskId { get; }
    IOahuState<string> TaskTitle { get; }
    IOahuState<bool> IsFavorite { get; }
}

[OahuContract]
public interface ITaskDetailViewModel
{
    IOahuState<string> Title { get; }
    IOahuState<bool> IsFavorite { get; }
    void ToggleFavorite();
}

public sealed class ProjectTask : ITaskDetailViewModel
{
    private readonly StateSource<bool> _favorite = new(false);

    public IOahuState<string> Title { get; } = new StateSource<string>("Check the proof");
    public IOahuState<bool> IsFavorite => _favorite;

    public void ToggleFavorite() => _favorite.Set(!_favorite.Current);
}
