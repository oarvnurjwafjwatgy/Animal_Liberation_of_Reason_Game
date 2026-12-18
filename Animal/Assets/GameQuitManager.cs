using UnityEngine;
using UnityEngine.InputSystem;

public class GameQuitManager : MonoBehaviour
{
    private static GameQuitManager instance;

	private void Awake()
	{
		//シーン切り替え時の重複防止
		if (instance != null && instance != null)
		{
			Destroy(gameObject);
			return;
		}
		instance = this;
		DontDestroyOnLoad(gameObject);//シーン切り替えても破棄しない
	}

	private void Update()
	{
		// 新Input System対応のEscキー判定（ビルド後・エディタ両対応）
		if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
		{
			QuitGame();
		}
	}

	public void QuitGame()
	{
#if UNITY_EDITOR
		//Unityエディタ上でテストしている場合再生停止
		UnityEditor.EditorApplication.isPlaying = false;
#else
		// ビルドした実行ファイル（.exeなど）の場合はアプリを終了する
		Application.Quit();
#endif
	}
}
