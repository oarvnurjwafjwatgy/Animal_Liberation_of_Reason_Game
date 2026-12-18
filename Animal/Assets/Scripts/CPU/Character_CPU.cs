using System.Collections.Generic;
using UnityEngine;
using A_CT = NormalAttack_CoolTime;
using CharaType = CharacterType;

/****自動アタッチ**************/
[RequireComponent(typeof(CPU_TargetSearcher))]
[RequireComponent(typeof(CPU_MovementHandler))]
[RequireComponent(typeof(CPU_AttackHandler))]
public class Character_CPU : MonoBehaviour
{
	[Header("CPU設定")]
	public Transform targetEnemy;   //狙うPlayerのTransform
	public Transform targetNut;     //狙う木の実のTransform

	private Character_Status myStatus;
	private CPU_TargetSearcher searcher;
	private CPU_MovementHandler movement;
	private CPU_AttackHandler attackHandler;
	private Rigidbody rb;
	private Animator animator;
	private NutsEffectManager nuts;
	private GameObject cpuNormalObject;
	private GameObject cpuReasonObject;
	private InputPlayer playerRef;
	private List<Character_Status> allPlayers = new List<Character_Status>();
	private float stuckTimer = 0f;

	[SerializeField] private float roamRadius = 12f;    // 放浪範囲
	[SerializeField] private float wanderInterval = 3f; // 目的地を変える間隔（秒）

	private float stuckCheckTimer = 0f;
	private float lowHpFightTimer = 0f; // ピンチ時に反撃を続けている時間
	private EffectManager effectManager;
	private bool isDeadHandled = false; // 死亡処理を1回だけ実行するためのフラグ

	[Header("CPU思考バランス設定")]
	[SerializeField] private float decisionInterval = 4.0f; // 攻撃中に気まぐれ判定を行う間隔（秒）
	[SerializeField, Range(0f, 1f)] private float nutSwitchChance = 0.30f;   // 木の実に戻る確率
	[SerializeField, Range(0f, 1f)] private float enemySwitchChance = 0.35f; // 別の敵へ切り替える確率
	[SerializeField] private float nutFocusDuration = 3.0f;					 // 木の実優先を続ける時間（秒）
	[SerializeField, Range(0.05f, 0.9f)]
	private float revertDamageRatio = 0.25f; // 解放中にこの割合のHPを削られたら通常に戻る

	private float decisionTimer = 0f;
	private float nutFocusTimer = 0f;
	private int hpAtModeChange = -1; // 理性解放した瞬間のHP
	public bool IsFocusingNut => nutFocusTimer > 0f; // CPUBrainから参照する用
	public float LowHpFightTimer => lowHpFightTimer; // CPUBrainから参照する用
	private float targetLockTimer = 0f;

	private void Awake()
	{
		TryGetComponent(out rb);
		TryGetComponent(out nuts);
		myStatus = GetComponent<Character_Status>();
		searcher = GetComponent<CPU_TargetSearcher>();
		movement = GetComponent<CPU_MovementHandler>();
		attackHandler = GetComponent<CPU_AttackHandler>();
		playerRef = GetComponent<InputPlayer>();

		GameObject effObj = GameObject.Find("EffectManager");
		if (effObj != null) effectManager = GetComponent<EffectManager>();
	}

	void Start()
	{
		SearchForTarget(); // 定期的にターゲットを見直す（0.5秒ごとに周囲を索敵）
		InvokeRepeating(nameof(SearchForTarget), 0.5f, 0.5f);
	}

	private void CheckAnimator()
	{
		if (animator != null) return;
		animator = GetComponentInChildren<Animator>();
		if (animator != null)
		{
			animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
			Debug.Log($"{gameObject.name} (CPU) のAnimatorを捕捉しました。Cullingを解除。");
		}
	}

	public void SetAllPlayersList(List<Character_Status> playersList)
	{
		allPlayers = playersList;
		//プレイヤーリストをもらった瞬間に、1P(Player)からCollisionプレハブの参照を自動でコピーする
		if (searcher != null) searcher.Initialize(playersList);
		if (attackHandler != null) attackHandler.SetupCollisionPrefab(playersList);
	}

	public void SetupCPUModels(GameObject normal, GameObject reason)
	{
		this.cpuNormalObject = normal;
		this.cpuReasonObject = reason;
		animator = cpuNormalObject.GetComponentInChildren<Animator>();
		if (movement != null)
		{
			movement.Initialize(rb);
			movement.SetModels(normal, reason);
		}
	}

	public bool isInsideDamageZone = false; // 今デッドゾーンにいるか

	private void OnTriggerEnter(Collider other)
	{
		if (other.CompareTag("DamageZone")) isInsideDamageZone = true;
	}

	private void OnTriggerExit(Collider other)
	{
		if (other.CompareTag("DamageZone")) isInsideDamageZone = false;
	}

	private void Update()
	{
		InputPlayer inputCheck = GetComponent<InputPlayer>();
		if (inputCheck != null && !inputCheck.enabled)
		{
			if (movement != null) movement.StopImmediate();
			return;
		}

		if (myStatus == null || myStatus.CurrentHP <= 0 || myStatus.CurrentReason <= 0)
		{
			//movement?.StopImmediate();
			HandleDeath();
			return;
		}

		// 木の実が誰かに取られて消滅した時の安全クリア処理
		if (targetNut != null && (!targetNut.gameObject.activeInHierarchy || targetNut.gameObject == null))
		{
			targetNut = null;
		}

		// targetNutがnullのときはフィールド全体で木の実を探す
		if (targetNut == null)
		{
			Transform foundNut = searcher.SearchNut();
			if (foundNut != null) targetNut = foundNut;
		}

		// HPが半分以下で敵が近くにいるなら反撃タイマーを進める。敵がいないかHPが回復したらリセット。
		if (myStatus.CurrentHP <= myStatus.MaxHP / 2 && targetEnemy != null)
		{
			lowHpFightTimer += Time.deltaTime;
		}
		else lowHpFightTimer = 0f;

		// 理性解放中に一定以上ダメージを受けたら通常状態に戻る
		if (myStatus.GetMode() == ChangeMode.SPSIAL_ANIMAL && hpAtModeChange > 0)
		{
			int damageTaken = hpAtModeChange - myStatus.CurrentHP;
			float revertThreshold = myStatus.MaxHP * revertDamageRatio;
			if (damageTaken >= revertThreshold) PerformModeChange();
		}

		// 木の実優先タイマーの減算
		if (nutFocusTimer > 0f)
		{
			nutFocusTimer -= Time.deltaTime;
			if (targetNut == null) nutFocusTimer = 0f; // 途中で木の実がなくなったら即解除
		}
		else if (targetEnemy != null)
		{
			// 攻撃（敵追跡）が一定時間続いたら、気まぐれ判定を行う
			decisionTimer += Time.deltaTime;
			if (decisionTimer >= decisionInterval)
			{
				decisionTimer = 0f;
				float roll = Random.value;

				if (targetNut != null && roll < nutSwitchChance)
				{
					nutFocusTimer = nutFocusDuration; // 一定確率で木の実摂取へ切り替え
				}
				else if (roll < nutSwitchChance + enemySwitchChance)
				{
					// 一定確率で別の敵を狙いに行く
					if (searcher != null && searcher.TrySwitchToOtherEnemy(targetEnemy))
					{
						targetEnemy = searcher.TargetEnemy;
					}
				}
			}
		}
		else
		{
			decisionTimer = 0f;
		}

		// 判断
		CPUOrder currentOrder = CPUBrain.Think(myStatus, this, nuts);

		// 攻撃射程チェック
		bool hasTrueEnemy = (targetEnemy != null);
		bool inRange = (hasTrueEnemy && Vector3.Distance(transform.position, targetEnemy.position) < 2.5f);

		// 移動か攻撃か、どちらか一つだけを行う
		//if (inRange && currentOrder == CPUOrder.Attack) PerformAttack(currentOrder);
		//else PerformMovement(currentOrder);
		bool canAttack = inRange && currentOrder == CPUOrder.Attack && !IsFocusingNut;
		if (canAttack) PerformAttack(currentOrder);
		else PerformMovement(currentOrder);
	}

	private void PerformAttack(CPUOrder order)
	{
		movement.StopImmediate(); // 移動を止める

		if (targetEnemy != null)
		{
			Vector3 dir = targetEnemy.position - transform.position;
			dir.y = 0f;
			if (dir.sqrMagnitude > 0.0001f)
			{
				Quaternion rot = Quaternion.LookRotation(dir.normalized);
				if (cpuNormalObject != null) cpuNormalObject.transform.rotation = rot;
				if (cpuReasonObject != null) cpuReasonObject.transform.rotation = rot;
			}
		}
		string baseKeyName = (cpuNormalObject != null) ? cpuNormalObject.name : gameObject.name;
		attackHandler.HandleAttack(baseKeyName, targetEnemy, order, myStatus.CharaAnim, rb, animator, cpuNormalObject);
	}

	// 命令(order)に応じて移動ターゲットを選択する
	private void PerformMovement(CPUOrder order)
	{
		if (movement == null) movement = GetComponent<CPU_MovementHandler>();

		// 木の実関連の命令が来たら木の実を優先
		if ((order == CPUOrder.Retreat || order == CPUOrder.SearchNut) && targetNut != null)
			movement.CalculateMoveVelocity(targetNut, order, 5f);
		else
		{
			// Attack/WatchOut/EscapeDeadZone 等は targetEnemy を使う（null のときは movement 側で中央向け等を処理）
			movement.CalculateMoveVelocity(targetEnemy, order, 5f);
		}
	}

	private void UpdateStuckTimer()
	{
		if (rb.velocity.magnitude < 0.1f && targetEnemy != null)
		{
			stuckTimer += Time.deltaTime;
			// スタック時の回避挙動
			if (stuckTimer > 1.0f)
			{
				transform.Rotate(0, 90 * Time.deltaTime, 0);
				rb.AddForce(-transform.forward * 5f, ForceMode.Impulse);
			}
		}
		else stuckTimer = 0f;
	}

	public bool IsStuck()
	{
		// 1.5秒動けなかったら「スタック」とみなす
		return stuckTimer > 1.5f;
	}

	private void FixedUpdate()
	{
		if (rb == null || myStatus == null || myStatus.CurrentHP <= 0 || myStatus.CurrentReason <= 0) return;
		//実際の物理移動・回転・アニメ同期をコンポーネント側で実行
		if (movement != null) movement.ExecuteFixedUpdate(animator, attackHandler.IsAttacking);
	}

	//索敵処理を実行するメソッド
	private void SearchForTarget()
	{
		if (searcher != null)
		{
			searcher.Search();//索敵処理を実行
			targetEnemy = searcher.TargetEnemy;//ターゲットの参照を同期
		}
	}

	private void LateUpdate()
	{
		//Transform lookTarget = targetNut != null ? targetNut : targetEnemy;
		Transform lookTarget = null;
		bool isAttackingNow = (attackHandler != null && attackHandler.IsAttacking);

		if (isAttackingNow && targetEnemy != null) lookTarget = targetEnemy;
		else lookTarget = targetNut != null ? targetNut : targetEnemy;

		if (lookTarget == null) return;
		if (movement.IsAvoidingWall && !isAttackingNow) return;

		// CPUはターゲットへの方向を回転に。
		Vector3 directionToTarget = (lookTarget.position - transform.position).normalized;
		directionToTarget.y = 0; // 高さは無視
		if (directionToTarget != Vector3.zero)
		{
			// ターゲットを向くための回転値を作成
			Quaternion targetRotation = Quaternion.LookRotation(directionToTarget);
			// Playerがやっているようにモデルを回す
			if (cpuNormalObject != null) cpuNormalObject.transform.rotation = targetRotation;
			if (cpuReasonObject != null) cpuReasonObject.transform.rotation = targetRotation;
		}
	}

	public Transform SearchNut()
	{
		return searcher.SearchNut();
	}

	private bool IsAlive() => myStatus != null && myStatus.CurrentHP > 0 && myStatus.CurrentReason > 0;

	private void ExecuteAttack(CPUOrder order)
	{
		if (attackHandler == null) return;
		string name = (cpuNormalObject != null) ? cpuNormalObject.name : gameObject.name;
		attackHandler.HandleAttack(name, targetEnemy, order, myStatus.CharaAnim, rb, animator, cpuNormalObject);
	}

	// 倒れた際の処理
	private void HandleDeath()
	{
		if (isDeadHandled) return;
		isDeadHandled = true;

		movement?.StopImmediate();
		if (rb != null)
		{
			rb.velocity = Vector3.zero;
			rb.isKinematic = true; // 死体が滑ったり吹っ飛ばないように固定
		}

		// 当たり判定（コライダー）を無効化
		foreach (var col in GetComponentsInChildren<Collider>())
		{
			col.enabled = false;
		}

		// 定期索敵を止める
		CancelInvoke(nameof(SearchForTarget));

		// エフェクト関連
		if (effectManager == null) effectManager = FindAnyObjectByType<EffectManager>();//確実にエフェクトを出す
		if (effectManager != null)
		{
			effectManager.StopLoopEffect(this.transform);//ループが先に出てたら削除
			effectManager.PlayEffect("Common", 4, transform.position, transform.rotation, Vector3.one);
		}

		// 倒れるモーション
		if (animator != null) animator.SetInteger("State", 2);
		else
		{
			// Animatorを取得出来てない場合の保険
			if (effectManager != null)
			{
				effectManager.PlayEffect("Common", 4, transform.position, transform.rotation, Vector3.one);

				// モデルを非表示にする
				if (cpuNormalObject != null) cpuNormalObject.SetActive(false);
				if (cpuReasonObject != null) cpuReasonObject.SetActive(false);
			}
		}
	}


	// 理性開放:通常の切り替えシステム
	public void PerformModeChange()
	{
		if (myStatus == null) return;

		// 変身エフェクト
		if (effectManager == null) effectManager = FindObjectOfType<EffectManager>();
		if (effectManager != null)
		{
			effectManager.PlayEffect("Common", 0, transform.position, transform.rotation,
			new Vector3(2.0f, 2.0f, 2.0f), this.transform); //エフェクト呼び出し
		}

		// 動物ごとの変身SE
		if (AudioManager.Instance != null)
		{
			switch (myStatus.CharaAnim)
			{
				case CharaType.LION: AudioManager.Instance.PlaySEByIndex(8, 1.5f); break;
				case CharaType.OSTRICH: AudioManager.Instance.PlaySEByIndex(9, 1.5f); break;
				case CharaType.RHINOCELOS: AudioManager.Instance.PlaySEByIndex(10, 1.5f); break;
				case CharaType.RATEL: AudioManager.Instance.PlaySEByIndex(11, 1.5f); break;
			}
		}

		// ステータス側のモード変更
		myStatus.GetModeChange();

		bool isSpecial = (myStatus.GetMode() == ChangeMode.SPSIAL_ANIMAL);// 理性開放

		// 解放した瞬間のHPを記録。戻った時はリセット(思考用)
		hpAtModeChange = isSpecial ? myStatus.CurrentHP : -1;
		if (cpuNormalObject != null) cpuNormalObject.SetActive(!isSpecial);
		if (cpuReasonObject != null) cpuReasonObject.SetActive(isSpecial);

		GameObject activeModel = isSpecial ? cpuReasonObject : cpuNormalObject;
		if(activeModel != null) animator = activeModel.GetComponentInChildren<Animator>();
	}
}