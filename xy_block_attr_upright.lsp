;; ========================================================
;; XY工具箱 - 图块属性文字分组转正引擎 (xy_block_attr_upright.lsp)
;; 编码: ANSI / GBK (兼容全版本 AutoCAD、天正建筑与海龙环境)
;; 核心特性:
;;   1. 支持普通属性块与动态块 (*Uxxx 匿名块无损处理)
;;   2. 支持 4 种工作模式:
;;      0 = 成组协同转正 (按圆/框中心或邻近聚类整体回正，保持上下相对位置)
;;      1 = 单字各自原地转正 (绕自身包围盒中心回正)
;;      2 = 仅防倒置模式 (保留90度竖向，仅将倒置文字绕组中心翻转180度)
;;      3 = 整块标签回正 (专治非对称带框标签块，连框带字整体回正)
;;   3. 支持自定义目标角度 (0=随当前UCS水平, 1=自定义角度度数)
;;   4. 支持后台实时守卫静默调用 (xy:bau-run-on-handles)
;;   5. 命令规范: XKZZ / XKZ (X+块转正)
;; ========================================================

(vl-load-com)

(if (null *XY_BAU_MODE*) (setq *XY_BAU_MODE* 0))
(if (null *XY_BAU_ANG_MODE*) (setq *XY_BAU_ANG_MODE* 0))
(if (null *XY_BAU_CUSTOM_DEG*) (setq *XY_BAU_CUSTOM_DEG* 0.0))

;; --------------------------------------------------------
;; 1. 基础路径与配置持久化
;; --------------------------------------------------------
(defun xy:bau-get-dir ( / p )
  (if xy:get-toolbox-dir
    (xy:get-toolbox-dir)
    (progn
      (setq p (findfile "xy_block_attr_upright.lsp"))
      (if p (vl-filename-directory p) "")
    )
  )
)

(defun xy:bau-load-config ( / dir ini_path f line val )
  (setq dir (xy:bau-get-dir))
  (if (and dir (/= dir ""))
    (setq ini_path (strcat dir "/cmd_config.ini"))
    (setq ini_path (findfile "cmd_config.ini"))
  )
  (if (and ini_path (findfile ini_path))
    (progn
      (setq f (open ini_path "r"))
      (if f
        (progn
          (while (setq line (read-line f))
            (setq line (vl-string-trim " \t\r\n" line))
            (cond
              ((vl-string-search "BlockAttrUprightMode=" line)
               (setq val (substr line (+ (vl-string-search "BlockAttrUprightMode=" line) 22)))
               (setq *XY_BAU_MODE* (atoi (vl-string-trim " \t\r\n" val)))
              )
              ((vl-string-search "BlockAttrUprightAngleMode=" line)
               (setq val (substr line (+ (vl-string-search "BlockAttrUprightAngleMode=" line) 27)))
               (setq *XY_BAU_ANG_MODE* (atoi (vl-string-trim " \t\r\n" val)))
              )
              ((vl-string-search "BlockAttrUprightCustomDeg=" line)
               (setq val (substr line (+ (vl-string-search "BlockAttrUprightCustomDeg=" line) 27)))
               (setq *XY_BAU_CUSTOM_DEG* (atof (vl-string-trim " \t\r\n" val)))
              )
            )
          )
          (close f)
        )
      )
    )
  )
  *XY_BAU_MODE*
)

(defun xy:bau-save-kv ( key val-str / dir ini_path f lines line found )
  (setq dir (xy:bau-get-dir))
  (if (and dir (/= dir ""))
    (setq ini_path (strcat dir "/cmd_config.ini"))
    (setq ini_path (findfile "cmd_config.ini"))
  )
  (if ini_path
    (progn
      (setq lines nil found nil)
      (if (findfile ini_path)
        (progn
          (setq f (open ini_path "r"))
          (if f
            (progn
              (while (setq line (read-line f))
                (if (vl-string-search (strcat key "=") line)
                  (setq lines (cons (strcat key "=" val-str) lines)
                        found T)
                  (setq lines (cons line lines))
                )
              )
              (close f)
            )
          )
        )
      )
      (if (not found)
        (setq lines (cons (strcat key "=" val-str) lines))
      )
      (setq f (open ini_path "w"))
      (if f
        (progn
          (foreach l (reverse lines)
            (write-line l f)
          )
          (close f)
        )
      )
    )
  )
)

(defun xy:bau-set-mode ( new-mode / )
  (setq *XY_BAU_MODE* new-mode)
  (xy:bau-save-kv "BlockAttrUprightMode" (itoa new-mode))
  new-mode
)

(defun xy:bau-set-angle ( ang-mode deg / )
  (setq *XY_BAU_ANG_MODE* ang-mode)
  (setq *XY_BAU_CUSTOM_DEG* deg)
  (xy:bau-save-kv "BlockAttrUprightAngleMode" (itoa ang-mode))
  (xy:bau-save-kv "BlockAttrUprightCustomDeg" (rtos deg 2 4))
)

;; --------------------------------------------------------
;; 2. 数学角度与坐标变换辅助
;; --------------------------------------------------------
(defun xy:bau-norm-angle ( ang / two-pi )
  (setq two-pi (* 2.0 pi))
  (while (<= ang (- pi)) (setq ang (+ ang two-pi)))
  (while (> ang pi) (setq ang (- ang two-pi)))
  ang
)

(defun xy:bau-deg2rad ( deg / )
  (* deg (/ pi 180.0))
)

(defun xy:bau-get-target-angle ( / base-ang )
  (setq base-ang (angle '(0.0 0.0 0.0) (trans '(1.0 0.0 0.0) 1 0 T)))
  (if (= *XY_BAU_ANG_MODE* 1)
    (xy:bau-norm-angle (+ base-ang (xy:bau-deg2rad *XY_BAU_CUSTOM_DEG*)))
    base-ang
  )
)

(defun xy:bau-calc-delta ( cur-ang target-ang mode / raw-diff )
  (setq raw-diff (xy:bau-norm-angle (- target-ang cur-ang)))
  (if (= mode 2)
    ;; 仅防倒置(可读性模式): 偏差在 (-90, 90] 内保持不变, 否则翻转 180 度
    (if (and (> raw-diff (- (/ pi 2.0) 1e-4)) (<= raw-diff (+ (/ pi 2.0) 1e-4)))
      0.0
      pi
    )
    raw-diff
  )
)

(defun xy:bau-mcs-to-wcs ( pt blk-origin ins-pt rot sx sy sz ins-ent / lx ly lz rx ry r-cos r-sin ocs-pt )
  (setq lx (- (car pt) (car blk-origin))
        ly (- (cadr pt) (cadr blk-origin))
        lz (- (if (caddr pt) (caddr pt) 0.0) (if (caddr blk-origin) (caddr blk-origin) 0.0)))
  (setq lx (* lx sx)
        ly (* ly sy)
        lz (* lz sz))
  (setq r-cos (cos rot)
        r-sin (sin rot))
  (setq rx (- (* lx r-cos) (* ly r-sin))
        ry (+ (* lx r-sin) (* ly r-cos)))
  (setq ocs-pt (list (+ (car ins-pt) rx)
                     (+ (cadr ins-pt) ry)
                     (+ (if (caddr ins-pt) (caddr ins-pt) 0.0) lz)))
  (trans ocs-pt ins-ent 0)
)

;; --------------------------------------------------------
;; 3. 提取图块内的圆与闭合矩形轮廓中心 (WCS)
;; --------------------------------------------------------
(defun xy:bau-get-block-centers ( ins-ent ins-vla / blk-name blk-tbl blk-dxf blk-origin ins-dxf ins-pt rot sx sy sz scale-max ent dxf etype c-pt r w-pt pts xs ys minx maxx miny maxy w h cx cy centers )
  (setq blk-name (vla-get-Name ins-vla))
  (setq blk-tbl (tblobjname "BLOCK" blk-name))
  (if blk-tbl
    (progn
      (setq blk-dxf (entget blk-tbl))
      (setq blk-origin (cdr (assoc 10 blk-dxf)))
      (if (null blk-origin) (setq blk-origin '(0.0 0.0 0.0)))
      (setq ins-dxf (entget ins-ent))
      (setq ins-pt (cdr (assoc 10 ins-dxf))
            rot    (cdr (assoc 50 ins-dxf))
            sx     (cdr (assoc 41 ins-dxf))
            sy     (cdr (assoc 42 ins-dxf))
            sz     (cdr (assoc 43 ins-dxf)))
      (if (null rot) (setq rot 0.0))
      (if (or (null sx) (zerop sx)) (setq sx 1.0))
      (if (or (null sy) (zerop sy)) (setq sy 1.0))
      (if (or (null sz) (zerop sz)) (setq sz 1.0))
      (setq scale-max (max (abs sx) (abs sy)))

      (setq ent (entnext blk-tbl))
      (while ent
        (setq dxf (entget ent))
        (setq etype (cdr (assoc 0 dxf)))
        (cond
          ((= etype "CIRCLE")
           (setq c-pt (cdr (assoc 10 dxf))
                 r    (cdr (assoc 40 dxf)))
           (if (and c-pt r (> r 0.0))
             (progn
               (setq w-pt (xy:bau-mcs-to-wcs c-pt blk-origin ins-pt rot sx sy sz ins-ent))
               (setq centers (cons (list w-pt (* r scale-max) c-pt r) centers))
             )
           )
          )
          ((and (= etype "LWPOLYLINE") (= 1 (logand 1 (cdr (assoc 70 dxf)))))
           (setq pts nil)
           (foreach item dxf
             (if (= (car item) 10)
               (setq pts (cons (cdr item) pts))
             )
           )
           (if (>= (length pts) 2)
             (progn
               (setq xs (mapcar 'car pts)
                     ys (mapcar 'cadr pts))
               (setq minx (apply 'min xs) maxx (apply 'max xs)
                     miny (apply 'min ys) maxy (apply 'max ys))
               (setq w (- maxx minx)
                     h (- maxy miny))
               (if (and (> w 0.0) (> h 0.0) (< (/ (max w h) (min w h)) 1.6))
                 (progn
                   (setq cx (/ (+ minx maxx) 2.0)
                         cy (/ (+ miny maxy) 2.0))
                   (setq w-pt (xy:bau-mcs-to-wcs (list cx cy 0.0) blk-origin ins-pt rot sx sy sz ins-ent))
                   (setq centers (cons (list w-pt (* (/ (max w h) 2.0) scale-max) (list cx cy 0.0) (/ (max w h) 2.0)) centers))
                 )
               )
             )
           )
          )
        )
        (setq ent (entnext ent))
      )
    )
  )
  (reverse centers)
)

;; --------------------------------------------------------
;; 4. 属性包围盒与可见性读取
;; --------------------------------------------------------
(defun xy:bau-get-attr-info ( attr-vla / min-var max-var res p1 p2 cx cy h )
  (if (and (= (vla-get-Invisible attr-vla) :vlax-false)
           (/= (vl-string-trim " \t\r\n" (vla-get-TextString attr-vla)) ""))
    (progn
      (setq res (vl-catch-all-apply 'vla-GetBoundingBox (list attr-vla 'min-var 'max-var)))
      (if (not (vl-catch-all-error-p res))
        (progn
          (setq p1 (vlax-safearray->list min-var)
                p2 (vlax-safearray->list max-var))
          (setq cx (/ (+ (car p1) (car p2)) 2.0)
                cy (/ (+ (cadr p1) (cadr p2)) 2.0))
          (setq h (vla-get-Height attr-vla))
          (if (or (null h) (<= h 0.0)) (setq h (abs (- (cadr p2) (cadr p1)))))
          (list attr-vla (list cx cy 0.0) p1 p2 h)
        )
      )
    )
  )
)

;; --------------------------------------------------------
;; 5. 图层解锁与恢复
;; --------------------------------------------------------
(defun xy:bau-unlock-all-layers ( / doc lyrs locked-list )
  (setq doc (vla-get-ActiveDocument (vlax-get-acad-object)))
  (setq lyrs (vla-get-Layers doc))
  (vlax-for lyr lyrs
    (if (= (vla-get-Lock lyr) :vlax-true)
      (progn
        (setq locked-list (cons lyr locked-list))
        (vl-catch-all-apply 'vla-put-Lock (list lyr :vlax-false))
      )
    )
  )
  locked-list
)

(defun xy:bau-restore-layers ( locked-list / )
  (foreach lyr locked-list
    (vl-catch-all-apply 'vla-put-Lock (list lyr :vlax-true))
  )
)

;; --------------------------------------------------------
;; 6. 核心逻辑: 单个图块属性转正 / 整块回正处理
;; --------------------------------------------------------
(defun xy:bau-rotate-group ( attr-infos rot-center target-ang mode / first-attr a cur-ang delta changed )
  (setq changed 0)
  (if attr-infos
    (progn
      (setq first-attr (car (car attr-infos)))
      (foreach item attr-infos
        (setq a (car item))
        (if (= (vla-get-Backward a) :vlax-true)
          (vl-catch-all-apply 'vla-put-Backward (list a :vlax-false))
        )
        (if (= (vla-get-UpsideDown a) :vlax-true)
          (vl-catch-all-apply 'vla-put-UpsideDown (list a :vlax-false))
        )
      )
      (setq cur-ang (vla-get-Rotation first-attr))
      (setq delta (xy:bau-calc-delta cur-ang target-ang mode))
      (if (> (abs delta) 1e-5)
        (foreach item attr-infos
          (if (not (vl-catch-all-error-p
                     (vl-catch-all-apply 'vla-Rotate (list (car item) (vlax-3d-point rot-center) delta))))
            (setq changed (1+ changed))
          )
        )
      )
    )
  )
  changed
)

(defun xy:bau-cluster-free-attrs ( free-infos / n visited clusters i queue grp cur-idx cur-item cur-c cur-h j j-item j-c j-h dist thresh minx maxx miny maxy p1 p2 g-center )
  (setq n (length free-infos))
  (setq visited nil)
  (setq i 0)
  (while (< i n)
    (if (not (member i visited))
      (progn
        (setq visited (cons i visited))
        (setq queue (list i))
        (setq grp nil)
        (while queue
          (setq cur-idx (car queue)
                queue   (cdr queue))
          (setq cur-item (nth cur-idx free-infos))
          (setq grp (cons cur-item grp))
          (setq cur-c (cadr cur-item)
                cur-h (nth 4 cur-item))
          (setq j 0)
          (while (< j n)
            (if (not (member j visited))
              (progn
                (setq j-item (nth j free-infos))
                (setq j-c (cadr j-item)
                      j-h (nth 4 j-item))
                (setq dist (distance cur-c j-c))
                (setq thresh (* 2.5 (max cur-h j-h)))
                (if (<= dist thresh)
                  (progn
                    (setq visited (cons j visited))
                    (setq queue (append queue (list j)))
                  )
                )
              )
            )
            (setq j (1+ j))
          )
        )
        (setq minx 1e99 maxx -1e99 miny 1e99 maxy -1e99)
        (foreach item grp
          (setq p1 (nth 2 item)
                p2 (nth 3 item))
          (if (< (car p1) minx) (setq minx (car p1)))
          (if (> (car p2) maxx) (setq maxx (car p2)))
          (if (< (cadr p1) miny) (setq miny (cadr p1)))
          (if (> (cadr p2) maxy) (setq maxy (cadr p2)))
        )
        (setq g-center (list (/ (+ minx maxx) 2.0) (/ (+ miny maxy) 2.0) 0.0))
        (setq clusters (cons (list g-center grp) clusters))
      )
    )
    (setq i (1+ i))
  )
  clusters
)

(defun xy:bau-process-whole-block ( ins-vla target-ang / min-var max-var res p1 p2 b-center cur-rot delta )
  (if (and xy:rotate-whole-block-by-frame
           (= (xy:rotate-whole-block-by-frame (vla-get-Handle ins-vla) target-ang) 1))
    1
    (progn
      (setq cur-rot (vla-get-Rotation ins-vla))
      (setq delta (xy:bau-norm-angle (- target-ang cur-rot)))
      (if (> (abs delta) 1e-5)
        (progn
          (setq res (vl-catch-all-apply 'vla-GetBoundingBox (list ins-vla 'min-var 'max-var)))
          (if (not (vl-catch-all-error-p res))
            (progn
              (setq p1 (vlax-safearray->list min-var)
                    p2 (vlax-safearray->list max-var))
              (setq b-center (list (/ (+ (car p1) (car p2)) 2.0)
                                   (/ (+ (cadr p1) (cadr p2)) 2.0)
                                   0.0))
              (if (not (vl-catch-all-error-p
                         (vl-catch-all-apply 'vla-Rotate (list ins-vla (vlax-3d-point b-center) delta))))
                1
                0
              )
            )
            0
          )
        )
        0
      )
    )
  )
)

(defun xy:bau-fix-circle-vertical-order ( ins-ent ins-vla attr-infos rot-center target-ang local-pt local-r / blk-name blk-tbl attdef-ys local-attdef-ys ent dxf tag ap1 ap2 ax ay up-x up-y live-infos li a1 a2 t1 t2 def-y1 def-y2 wcs-y1 wcs-y2 inverted moved c1 cy-proj delta-v mv-vec )
  ;; 先刷新旋转后的实时坐标，避免沿用旋转前旧坐标导致二次错位
  (setq moved 0)
  (setq live-infos nil)
  (foreach item attr-infos
    (setq li (xy:bau-get-attr-info (car item)))
    (if li (setq live-infos (cons li live-infos)))
  )
  (setq attr-infos (reverse live-infos))
  (if (and attr-infos (>= (length attr-infos) 1))
    (progn
      (setq blk-name (vla-get-Name ins-vla))
      (setq blk-tbl (tblobjname "BLOCK" blk-name))
      (if blk-tbl
        (progn
          (setq ent (entnext blk-tbl))
          (while ent
            (setq dxf (entget ent))
            (if (= (cdr (assoc 0 dxf)) "ATTDEF")
              (progn
                (setq tag (strcase (cdr (assoc 2 dxf))))
                (setq ap1 (cdr (assoc 10 dxf))
                      ap2 (cdr (assoc 11 dxf)))
                (if (and ap2 (or (/= (cdr (assoc 72 dxf)) 0) (/= (cdr (assoc 74 dxf)) 0)))
                  (setq ax (car ap2) ay (cadr ap2))
                  (setq ax (car ap1) ay (cadr ap1))
                )
                (if (and local-pt local-r (<= (distance (list ax ay 0.0) local-pt) (* local-r 1.15)))
                  (if (not (assoc tag local-attdef-ys))
                    (setq local-attdef-ys (cons (cons tag ay) local-attdef-ys))
                  )
                )
                (if (not (assoc tag attdef-ys))
                  (setq attdef-ys (cons (cons tag ay) attdef-ys))
                )
              )
            )
            (setq ent (entnext ent))
          )
        )
      )
      (if (and (null attdef-ys) (vlax-property-available-p ins-vla 'EffectiveName))
        (progn
          (setq blk-tbl (tblobjname "BLOCK" (vla-get-EffectiveName ins-vla)))
          (if blk-tbl
            (progn
              (setq ent (entnext blk-tbl))
              (while ent
                (setq dxf (entget ent))
                (if (= (cdr (assoc 0 dxf)) "ATTDEF")
                  (progn
                    (setq tag (strcase (cdr (assoc 2 dxf))))
                    (setq ap1 (cdr (assoc 10 dxf))
                          ap2 (cdr (assoc 11 dxf)))
                    (if (and ap2 (or (/= (cdr (assoc 72 dxf)) 0) (/= (cdr (assoc 74 dxf)) 0)))
                      (setq ax (car ap2) ay (cadr ap2))
                      (setq ax (car ap1) ay (cadr ap1))
                    )
                    (if (and local-pt local-r (<= (distance (list ax ay 0.0) local-pt) (* local-r 1.15)))
                      (if (not (assoc tag local-attdef-ys))
                        (setq local-attdef-ys (cons (cons tag ay) local-attdef-ys))
                      )
                    )
                    (if (not (assoc tag attdef-ys))
                      (setq attdef-ys (cons (cons tag ay) attdef-ys))
                    )
                  )
                )
                (setq ent (entnext ent))
              )
            )
          )
        )
      )
      (if local-attdef-ys (setq attdef-ys local-attdef-ys))
      (if attdef-ys
        (progn
          (setq up-x (- (sin target-ang))
                up-y (cos target-ang))
          (setq inverted nil)
          (if (>= (length attr-infos) 2)
            (foreach a1 attr-infos
              (setq t1 (strcase (vla-get-TagString (car a1))))
              (setq def-y1 (cdr (assoc t1 attdef-ys)))
              (if def-y1
                (progn
                  (setq wcs-y1 (+ (* (- (car (cadr a1)) (car rot-center)) up-x)
                                  (* (- (cadr (cadr a1)) (cadr rot-center)) up-y)))
                  (foreach a2 attr-infos
                    (if (not (eq a1 a2))
                      (progn
                        (setq t2 (strcase (vla-get-TagString (car a2))))
                        (setq def-y2 (cdr (assoc t2 attdef-ys)))
                        (if (and def-y2 (> (- def-y1 def-y2) 0.1))
                          (progn
                            (setq wcs-y2 (+ (* (- (car (cadr a2)) (car rot-center)) up-x)
                                            (* (- (cadr (cadr a2)) (cadr rot-center)) up-y)))
                            (if (< (- wcs-y1 wcs-y2) -0.1)
                              (setq inverted T)
                            )
                          )
                        )
                      )
                    )
                  )
                )
              )
            )
            (if local-pt
              (progn
                (setq a1 (car attr-infos))
                (setq t1 (strcase (vla-get-TagString (car a1))))
                (setq def-y1 (cdr (assoc t1 attdef-ys)))
                (if def-y1
                  (progn
                    (setq wcs-y1 (+ (* (- (car (cadr a1)) (car rot-center)) up-x)
                                    (* (- (cadr (cadr a1)) (cadr rot-center)) up-y)))
                    (if (or (and (> (- def-y1 (cadr local-pt)) 0.1) (< wcs-y1 -0.1))
                            (and (< (- def-y1 (cadr local-pt)) -0.1) (> wcs-y1 0.1)))
                      (setq inverted T)
                    )
                  )
                )
              )
            )
          )
          (if inverted
            (foreach item attr-infos
              (setq c1 (cadr item))
              (setq cy-proj (+ (* (- (car c1) (car rot-center)) up-x)
                               (* (- (cadr c1) (cadr rot-center)) up-y)))
              (setq delta-v (* -2.0 cy-proj))
              (setq mv-vec (list (* delta-v up-x) (* delta-v up-y) 0.0))
              (if (not (vl-catch-all-error-p
                         (vl-catch-all-apply 'vla-Move (list (car item) (vlax-3d-point '(0.0 0.0 0.0)) (vlax-3d-point mv-vec)))))
                (setq moved (1+ moved))
              )
            )
          )
        )
      )
    )
  )
  moved
)

(defun xy:bau-process-insert ( ins-ent mode target-ang / ins-vla raw-attrs info attr-infos centers circle-groups free-infos c-pt best-idx best-dist idx c-item r d existing clusters total-changed aligned )
  (setq total-changed 0)
  (setq ins-vla (vlax-ename->vla-object ins-ent))
  (if (and (= mode 0)
           (= (vla-get-HasAttributes ins-vla) :vlax-true)
           xy:align-block-by-frame
           (= (setq aligned (xy:align-block-by-frame (cdr (assoc 5 (entget ins-ent))))) 1))
    (setq total-changed 1)
    (if (= mode 3)
      (setq total-changed (xy:bau-process-whole-block ins-vla target-ang))
      (if (= (vla-get-HasAttributes ins-vla) :vlax-true)
        (progn
          (setq raw-attrs (vlax-invoke ins-vla 'GetAttributes))
          (foreach a raw-attrs
            (setq info (xy:bau-get-attr-info a))
            (if info (setq attr-infos (cons info attr-infos)))
          )
          (setq attr-infos (reverse attr-infos))

          (if attr-infos
            (if (= mode 1)
              (foreach info attr-infos
                (setq total-changed (+ total-changed (xy:bau-rotate-group (list info) (cadr info) target-ang mode)))
              )
              (progn
                (setq centers (xy:bau-get-block-centers ins-ent ins-vla))
                (foreach info attr-infos
                  (setq c-pt (cadr info))
                  (setq best-idx nil best-dist 1e99 idx 0)
                  (foreach c-item centers
                    (setq r (cadr c-item))
                    (setq d (distance c-pt (car c-item)))
                    (if (and (<= d (* r 1.15)) (< d best-dist))
                      (setq best-dist d best-idx idx)
                    )
                    (setq idx (1+ idx))
                  )
                  (if best-idx
                    (progn
                      (setq existing (assoc best-idx circle-groups))
                      (if existing
                        (setq circle-groups
                               (subst (list best-idx (cadr existing) (cons info (caddr existing)) (cadddr existing) (nth 4 existing))
                                      existing
                                      circle-groups))
                        (setq circle-groups
                               (cons (list best-idx (car (nth best-idx centers)) (list info) (caddr (nth best-idx centers)) (cadddr (nth best-idx centers)))
                                     circle-groups))
                      )
                    )
                    (setq free-infos (cons info free-infos))
                  )
                )
                (foreach grp-pair circle-groups
                  (setq total-changed (+ total-changed
                                         (xy:bau-rotate-group (reverse (caddr grp-pair)) (cadr grp-pair) target-ang mode)))
                  (if (/= mode 1)
                    (setq total-changed (+ total-changed
                                           (xy:bau-fix-circle-vertical-order ins-ent ins-vla (reverse (caddr grp-pair)) (cadr grp-pair) target-ang (cadddr grp-pair) (nth 4 grp-pair))))
                  )
                )
                (if free-infos
                  (progn
                    (setq clusters (xy:bau-cluster-free-attrs (reverse free-infos)))
                    (foreach cl clusters
                      (setq total-changed (+ total-changed
                                             (xy:bau-rotate-group (cadr cl) (car cl) target-ang mode)))
                    )
                  )
                )
              )
            )
          )
        )
      )
    )
  )
  total-changed
)

;; --------------------------------------------------------
;; 7. 供 C# 实时自动守卫调用的静默接口 (按句柄列表批量处理)
;; --------------------------------------------------------
(defun xy:bau-run-on-handles ( handles / locked-lyrs target-ang ent cnt total )
  (xy:bau-load-config)
  (setq total 0)
  (if handles
    (progn
      (setq locked-lyrs (xy:bau-unlock-all-layers))
      (setq target-ang (xy:bau-get-target-angle))
      (foreach h handles
        (setq ent (handent h))
        (if (and ent (entget ent) (= (cdr (assoc 0 (entget ent))) "INSERT"))
          (progn
            (setq cnt (xy:bau-process-insert ent *XY_BAU_MODE* target-ang))
            (setq total (+ total cnt))
          )
        )
      )
      (xy:bau-restore-layers locked-lyrs)
    )
  )
  total
)

;; --------------------------------------------------------
;; 8. 主命令入口: XY_BLOCK_ATTR_UPRIGHT (XKZZ / XKZ)
;; --------------------------------------------------------
(defun xy:bau-mode-name ( m / )
  (cond
    ((= m 0) "成组协同转正(保持圆内/框内相对位置)")
    ((= m 1) "单字各自原地转正")
    ((= m 2) "仅防倒置(保留90度竖向，倒字翻正180度)")
    ((= m 3) "整块标签回正(连框带字整体回正)")
    (T "成组协同转正")
  )
)

(defun c:XY_BLOCK_ATTR_UPRIGHT ( / old-err doc mode locked-lyrs target-ang loop kw ss pre-ss i ins-cnt attr-cnt ent ent-type cnt new-deg ang-kw extra-handles )
  (setq doc (vla-get-ActiveDocument (vlax-get-acad-object)))
  (setq locked-lyrs nil)
  (setq old-err *error*)

  (defun *error* ( msg )
    (if locked-lyrs (xy:bau-restore-layers locked-lyrs))
    (vl-catch-all-apply 'vla-EndUndoMark (list doc))
    (setq *error* old-err)
    (if (and msg (not (wcmatch (strcase msg) "*BREAK*,*CANCEL*,*EXIT*")))
      (princ (strcat "\n[XY工具箱] 图块属性转正异常: " msg))
    )
    (princ)
  )

  (xy:bau-load-config)
  (setq mode *XY_BAU_MODE*)

  (setq pre-ss (ssget "_I" '((0 . "INSERT,TEXT,MTEXT,MULTILEADER"))))
  (if pre-ss
    (setq ss pre-ss)
    (progn
      (setq loop T ss nil)
      (while loop
        (princ (strcat "\n[XY工具箱-块字转正] 模式: " (xy:bau-mode-name mode)
                       " | 目标角: " (if (= *XY_BAU_ANG_MODE* 0) "随UCS水平(0度)" (strcat (rtos *XY_BAU_CUSTOM_DEG* 2 1) "度"))))
        (initget "M A")
        (setq kw (entsel "\n请点选图块/文字，或直接回车进入框选 [切换模式(M)/设目标角(A)]: "))
        (cond
          ((= kw "M")
           (setq mode (rem (1+ mode) 4))
           (xy:bau-set-mode mode)
           (princ (strcat "\n>> 已切换为: " (xy:bau-mode-name mode)))
          )
          ((= kw "A")
           (initget "U")
           (setq ang-kw (getreal "\n请输入目标角度(度) 或 [随当前UCS水平(U)] <0>: "))
           (cond
             ((= ang-kw "U")
              (xy:bau-set-angle 0 0.0)
              (princ "\n>> 目标角度已设为: 随当前 UCS 水平 (0度)")
             )
             ((numberp ang-kw)
              (xy:bau-set-angle 1 ang-kw)
              (princ (strcat "\n>> 目标角度已设为: " (rtos ang-kw 2 1) " 度"))
             )
             (T
              (xy:bau-set-angle 0 0.0)
              (princ "\n>> 目标角度已设为: 随当前 UCS 水平 (0度)")
             )
           )
          )
          ((= (type kw) 'LIST)
           (if (member (cdr (assoc 0 (entget (car kw)))) '("INSERT" "TEXT" "MTEXT" "MULTILEADER"))
             (progn
               (setq ss (ssadd (car kw)))
               (setq loop nil)
             )
             (princ "\n[提示] 所选对象不是图块或文字，请重新选择。")
           )
          )
          (T
           (princ "\n请框选需要转正的图块或文字(支持属性块/引线块/单行多行文字): ")
           (setq ss (ssget '((0 . "INSERT,TEXT,MTEXT,MULTILEADER"))))
           (setq loop nil)
          )
        )
      )
    )
  )

  (if ss
    (progn
      (vla-StartUndoMark doc)
      (setq locked-lyrs (xy:bau-unlock-all-layers))
      (setq target-ang (xy:bau-get-target-angle))
      (setq ins-cnt 0 attr-cnt 0 i 0 extra-handles "")
      (while (< i (sslength ss))
        (setq ent (ssname ss i))
        (setq ent-type (cdr (assoc 0 (entget ent))))
        (if (= ent-type "INSERT")
          (progn
            (setq cnt (xy:bau-process-insert ent mode target-ang))
            (if (> cnt 0)
              (progn
                (setq ins-cnt (1+ ins-cnt))
                (setq attr-cnt (+ attr-cnt cnt))
              )
              (if (/= mode 3)
                (setq extra-handles (strcat extra-handles (cdr (assoc 5 (entget ent))) ","))
              )
            )
          )
          (setq extra-handles (strcat extra-handles (cdr (assoc 5 (entget ent))) ","))
        )
        (setq i (1+ i))
      )
      (if (and (/= extra-handles "") xy:upright-extra-handles)
        (setq attr-cnt (+ attr-cnt (xy:upright-extra-handles extra-handles)))
      )
      (xy:bau-restore-layers locked-lyrs)
      (setq locked-lyrs nil)
      (vla-EndUndoMark doc)
      (princ (strcat "\n[XY工具箱] 完成！共处理 " (itoa ins-cnt) " 个图块，修正 " (itoa attr-cnt) " 项。"))
    )
    (princ "\n[XY工具箱] 未选择有效图块或文字，已取消。")
  )

  (setq *error* old-err)
  (princ)
)

(defun c:XKZZ () (c:XY_BLOCK_ATTR_UPRIGHT))
(defun c:XKZ () (c:XY_BLOCK_ATTR_UPRIGHT))

(princ "\n[XY工具箱] 图块属性文字分组转正模块已就绪 (命令: XKZZ / XKZ)")
(princ)
