using Sirenix.OdinInspector;
using System.Collections.Generic;
using UnityEngine;

public class MusicPlayer : MonoBehaviour
{
    public AudioSource MusicSource;
    public List<AudioClip> MusicClips;

    private int _count;
    private int _currentSongIndex;
    void Start()
    {
        _count = MusicClips.Count;
        if (_count > 0)
        {
            _currentSongIndex = 0;
            PlayActualIndex();
        }
        else
        {
            Debug.LogError("MusicClips list has 0 songs.");
        }
    }

    [Button("Play Next")]
    public void PlayNext()
    {
        if (_count > 0)
        {
            MusicSource.Stop();
            int nextIndex = _currentSongIndex + 1;

            if (nextIndex <= _count - 1)
            {
                _currentSongIndex = nextIndex;
                PlayActualIndex();
            }
            else
            {
                _currentSongIndex = 0;
                PlayActualIndex();
            }
        }
        else
        {
            Debug.LogError("MusicClips list has 0 songs.");
        }
    }

    private void PlayActualIndex()
    {
        MusicSource.clip = MusicClips[_currentSongIndex];
        MusicSource.Play();
        Debug.Log($"Now playing: {MusicClips[_currentSongIndex].name}");
    }
}
