using UnityEngine;
using UnityEngine.SceneManagement;


public class TEST_SceneTransitor : MonoBehaviour
{
    void Start()
    {
        SceneManager.LoadScene("TEST2", LoadSceneMode.Single);
    }
}
