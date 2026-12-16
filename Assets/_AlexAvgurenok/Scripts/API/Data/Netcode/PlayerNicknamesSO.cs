using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

[CreateAssetMenu(fileName = "PlayerNicknames", menuName = "Scriptable Objects/PlayerNicknames")]
public class PlayerNicknamesSO : ScriptableObject
{
    [TextArea(40, 5)]
    [SerializeField] private string _nicknames;

    public IReadOnlyList<string> Nicknames => GetNicknamesList(_nicknames);

    private IReadOnlyList<string> GetNicknamesList(string nicknames)
    {
        if (string.IsNullOrEmpty(nicknames))
        {
            Debug.LogWarning("There is no list of nicknames");
            return new List<string>();
        }
        char[] delimiters = new[] { ' ', '\r', '\n' };
        return nicknames.Split(delimiters, StringSplitOptions.RemoveEmptyEntries).ToList();
    }
}