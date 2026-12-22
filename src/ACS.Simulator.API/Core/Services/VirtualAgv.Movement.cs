using ACS.Simulator.API.Core.Models;
using ACS.Simulator.API.Core.Utils;
using Microsoft.Extensions.Logging;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Mô phỏng chuyển động, phanh và đổi hướng theo từng đoạn đường.</summary>
public partial class VirtualAgv
{
    private async Task UpdateMovementAsync()
    {
        if (_pauseLatched || _currentState.Paused || _currentState.Errors.Count > 0)
        {
            if (_isMoving || _currentState.Driving)
            {
                if (_pauseLatched) _currentState.Paused = true;
                _isRotating = false;
                PauseMovement();
            }
            else
            {
                _currentSpeed = 0.0;
            }

            return;
        }

        if (!_isMoving)
        {
            _currentSpeed = 0.0;
            return;
        }

        if (_currentOrder == null || _currentOrder.Nodes == null ||
            _currentNodeIndex < 0 || _currentNodeIndex >= _currentOrder.Nodes.Count)
        {
            StopMovement();
            return;
        }

        double dx = _targetX - _currentX;
        double dy = _targetY - _currentY;
        double distance = Math.Sqrt(dx * dx + dy * dy);
        double rotationTolerance = 0.05; // khoảng 3°

        // Giữ hướng và tốc độ khi đi qua node thẳng không có action.
        if (distance < _movementConfig.Tolerance)
        {
            _currentX = _targetX;
            _currentY = _targetY;

            var currentNode = _currentOrder.Nodes[_currentNodeIndex];
            // Xe line từ: tới node phải đọc được tag RFID; thiếu tag → mất vị trí, dừng và báo lỗi.
            var reportedNodeId = ToReportedNodeId(currentNode.NodeId);
            if (_config.IsLineGuided && reportedNodeId is null)
            {
                StopMovement();
                await PublishStateAsync(true);
                return;
            }

            var cancel = PendingCancel;
            _currentState.LastNodeId = reportedNodeId ?? string.Empty;
            _currentState.LastNodeSequenceId = currentNode.SequenceId;
            _currentState.DistanceSinceLastNode = 0;

            _currentState.AgvPosition!.X = _currentX;
            _currentState.AgvPosition.Y = _currentY;
            _currentVisualization.AgvPosition!.X = _currentX;
            _currentVisualization.AgvPosition.Y = _currentY;

            // Chốt vị trí trước khi xóa tuyến để ACS nhận đúng node dừng trong gói FINISHED.
            if (cancel is not null)
            {
                FinishCancel(cancel);
                await PublishStateAsync(true);
                return;
            }
            if (TrySetupFlyThrough(currentNode, rotationTolerance)) return;
            if (TryContinueInPlaceArrivalRotation(rotationTolerance)) return;

            if (_arrivalTheta.HasValue) _currentTheta = NormalizeAngle(_arrivalTheta.Value);

            // Giữ Driving khi xe đi tiếp qua node trung gian.
            bool hasNodeActions = currentNode.Actions is { Count: > 0 };
            int nextIdx = _currentNodeIndex + 1;
            var nextNode = (_currentOrder != null && nextIdx >= 0 && nextIdx < _currentOrder.Nodes.Count)
                ? _currentOrder.Nodes[nextIdx]
                : null;
            bool willStop = hasNodeActions
                || nextNode == null
                || !nextNode.Released
                || _pauseLatched
                || _currentState.Paused == true
                || _currentState.Errors.Count > 0;

            _currentState.AgvPosition.Theta = ToServerTheta(_currentTheta);
            _currentVisualization.AgvPosition.Theta = ToServerTheta(_currentTheta);
            ZeroStoppedVelocities();
            _currentState.Driving = !willStop;
            _isMoving = false;
            FinishEdgeActions();
            _isRotating = false;
            _isReversing = false;
            _currentSpeed = 0.0;
            _arrivalTheta = null;
            _targetTheta = _currentTheta;

            _activeTrajectoryPoints = null;
            _currentTrajectorySegmentIndex = 0;

            if (willStop)
            {
                StopVisualizationTimer();

                await PublishStateAsync(true);
            }

            await ExecuteNodeActionsAsync(currentNode);
            await ExecuteNextNodeAsync();
            return;
        }

        // Trên đường cong, xe đổi hướng theo tiếp tuyến từng đoạn.
        bool isFollowingCurve = _activeTrajectoryPoints != null
            && _currentTrajectorySegmentIndex < _activeTrajectoryPoints.Count - 1;

        // Xe chỉ xoay tại chỗ khi lệch hướng lớn hoặc sắp dừng.
        double headingTarget = _targetTheta;
        double angleDiff = NormalizeAngle(headingTarget - _currentTheta);

        // Nhìn trước tới điểm dừng thật sự (node có action / node cuối / rẽ gấp),
        // không phanh về 0 ở node trung gian bay qua.
        double distanceToStop = PendingCancel is null ? ComputeDistanceToNextStop(distance) : distance;

        const double steerWhileMovingLimit = 0.6; // ~34°: nhỏ hơn thì vừa chạy vừa nắn
        bool needInPlaceRotation = !isFollowingCurve
            && Math.Abs(angleDiff) > rotationTolerance
            && (Math.Abs(angleDiff) > steerWhileMovingLimit || distanceToStop < 0.3);

        if (needInPlaceRotation)
        {
            _isRotating = true;
            _currentSpeed = 0.0;

            _currentState.Velocity!.Vx = 0;
            _currentState.Velocity.Vy = 0;
            _currentVisualization.Velocity!.Vx = 0;
            _currentVisualization.Velocity.Vy = 0;

            if (IsMovementBlocked(_currentX, _currentY, true)) return;

            _currentState.Driving = true;

            double rotationSpeed = 0.05; // rad/100ms ≈ 0.5 rad/s ≈ 28.6 °/s
            double rotationStep = Math.Sign(angleDiff) * Math.Min(Math.Abs(angleDiff), rotationSpeed);

            _currentTheta += rotationStep;
            _currentTheta = NormalizeAngle(_currentTheta);

            _currentState.AgvPosition!.Theta = ToServerTheta(_currentTheta);
            _currentState.Velocity!.Omega = rotationStep * 1000.0 / _movementConfig.MovementUpdateInterval;

            _currentVisualization.AgvPosition!.Theta = ToServerTheta(_currentTheta);
            _currentVisualization.Velocity!.Omega = _currentState.Velocity.Omega;

            return;
        }

        // Tăng tốc đến giới hạn của xe và phanh theo khoảng cách còn lại.
        _isRotating = false;

        // Vừa chạy vừa nắn lái về heading mục tiêu khi lệch nhỏ.
        if (!isFollowingCurve && Math.Abs(angleDiff) > rotationTolerance)
        {
            double steerRate = 0.05; // rad/tick, cùng tốc độ xoay tại chỗ
            double steerStep = Math.Sign(angleDiff) * Math.Min(Math.Abs(angleDiff), steerRate);
            _currentTheta = NormalizeAngle(_currentTheta + steerStep);
            _currentState.Velocity!.Omega = steerStep * 1000.0 / _movementConfig.MovementUpdateInterval;
            _currentVisualization.Velocity!.Omega = _currentState.Velocity.Omega;
        }
        else
        {
            _currentState.Velocity!.Omega = 0;
            _currentVisualization.Velocity!.Omega = 0;
        }

        double dt = _movementConfig.MovementUpdateInterval / 1000.0;
        double edgeLimit = _currentEdgeMaxSpeed > 0 ? _currentEdgeMaxSpeed : _movementConfig.MaxSpeed;
        double cruiseSpeed = Math.Min(edgeLimit, _movementConfig.MaxSpeed);
        cruiseSpeed = Math.Max(0.0, cruiseSpeed);
        // Phanh để kịp dừng tại ĐIỂM DỪNG: v = sqrt(2*a*d_stop).
        // Dùng max(distance, ...) để tick cuối vẫn về 0 êm, không vọt lố.
        double brakeSpeed = _movementConfig.Deceleration > 0 && distanceToStop > 0
            ? Math.Sqrt(2.0 * _movementConfig.Deceleration * distanceToStop)
            : cruiseSpeed;
        double targetSpeed = Math.Min(cruiseSpeed, brakeSpeed);
        if (_currentSpeed < targetSpeed)
        {
            double accel = _movementConfig.Acceleration > 0 ? _movementConfig.Acceleration : double.MaxValue;
            _currentSpeed = Math.Min(targetSpeed, _currentSpeed + accel * dt);
        }
        else if (_currentSpeed > targetSpeed)
        {
            double decel = _movementConfig.Deceleration > 0 ? _movementConfig.Deceleration : double.MaxValue;
            _currentSpeed = Math.Max(targetSpeed, _currentSpeed - decel * dt);
        }
        double fastSpeed = _currentSpeed;
        double stepDistance = fastSpeed * dt;

        double nextX, nextY;

        if (isFollowingCurve)
        {
            var currentSegEnd = _activeTrajectoryPoints![_currentTrajectorySegmentIndex + 1];
            double segDx = currentSegEnd.X - _currentX;
            double segDy = currentSegEnd.Y - _currentY;
            double segDist = Math.Sqrt(segDx * segDx + segDy * segDy);

            if (segDist <= stepDistance)
            {
                _currentTrajectorySegmentIndex++;
                nextX = currentSegEnd.X;
                nextY = currentSegEnd.Y;

                if (_currentTrajectorySegmentIndex < _activeTrajectoryPoints.Count - 1)
                {
                    var nextSeg = _activeTrajectoryPoints[_currentTrajectorySegmentIndex + 1];
                    _currentTheta = NormalizeAngle(Math.Atan2(nextSeg.Y - nextY, nextSeg.X - nextX));
                    if (_isReversing) _currentTheta = NormalizeAngle(_currentTheta + Math.PI);
                }
            }
            else
            {
                double ratio = stepDistance / segDist;
                nextX = _currentX + segDx * ratio;
                nextY = _currentY + segDy * ratio;

                _currentTheta = NormalizeAngle(Math.Atan2(segDy, segDx));
                if (_isReversing) _currentTheta = NormalizeAngle(_currentTheta + Math.PI);
            }

            dx = nextX - _currentX;
            dy = nextY - _currentY;
            distance = Math.Sqrt(dx * dx + dy * dy);
        }
        else
        {
            double ratio = Math.Min(stepDistance / distance, 1.0);
            nextX = _currentX + dx * ratio;
            nextY = _currentY + dy * ratio;
        }

        if (IsMovementBlocked(nextX, nextY, false)) return;

        // Kiểm tra lại pause ngay trước khi cập nhật vị trí.
        if (_pauseLatched || _currentState.Paused)
        {
            _currentState.Paused = true;
            PauseMovement();
            return;
        }

        _currentState.Driving = true;

        _currentX = nextX;
        _currentY = nextY;

        // Battery drain: xả theo thời gian chạy liên tục (ContinuousOperatingHours),
        // không theo quãng đường — tốc độ nào thì hết pin sau đúng từng ấy giờ chạy.
        if (_batteryConfig.Enabled && !_isCharging)
        {
            double elapsedMinutes = _movementConfig.MovementUpdateInterval / 60000.0;
            // Giữ mức pin thấp do người vận hành đặt thủ công.
            double drainFloor = _batteryLevel >= _batteryConfig.AutoDrainFloor
                ? _batteryConfig.AutoDrainFloor
                : 0.0;
            _batteryLevel = Math.Max(drainFloor, _batteryLevel - elapsedMinutes * _batteryConfig.DrainRateDrivingPerMinute);
            _currentState.BatteryState.BatteryCharge = _batteryLevel;
            _currentState.BatteryState.Reach = CalculateReach(_batteryLevel);
            await CheckBatteryWarningAsync();
        }

        _currentState.AgvPosition!.X = _currentX;
        _currentState.AgvPosition.Y = _currentY;
        _currentState.AgvPosition.Theta = ToServerTheta(_currentTheta);
        _currentState.Velocity!.Vx = distance > 0 ? (dx / distance) * fastSpeed : 0;
        _currentState.Velocity.Vy = distance > 0 ? (dy / distance) * fastSpeed : 0;
        _currentState.DistanceSinceLastNode += stepDistance;

        _currentVisualization.AgvPosition!.X = _currentX;
        _currentVisualization.AgvPosition.Y = _currentY;
        _currentVisualization.AgvPosition.Theta = ToServerTheta(_currentTheta);
        _currentVisualization.Velocity!.Vx = _currentState.Velocity.Vx;
        _currentVisualization.Velocity.Vy = _currentState.Velocity.Vy;
    }

    private bool TryContinueInPlaceArrivalRotation(double rotationTolerance)
    {
        if (!_arrivalTheta.HasValue) return false;

        var angleDiff = NormalizeAngle(_arrivalTheta.Value - _currentTheta);
        if (Math.Abs(angleDiff) <= rotationTolerance) return false;

        _currentSpeed = 0.0;

        _currentState.Velocity!.Vx = 0;
        _currentState.Velocity.Vy = 0;
        _currentVisualization.Velocity!.Vx = 0;
        _currentVisualization.Velocity.Vy = 0;

        if (IsMovementBlocked(_currentX, _currentY, true)) return true;

        _targetTheta = NormalizeAngle(_arrivalTheta.Value);
        _isRotating = true;
        _currentState.Driving = true;

        double rotationSpeed = 0.05; // rad/100ms ≈ 0.5 rad/s ≈ 28.6 °/s
        double rotationStep = Math.Sign(angleDiff) * Math.Min(Math.Abs(angleDiff), rotationSpeed);

        _currentTheta = NormalizeAngle(_currentTheta + rotationStep);

        _currentState.AgvPosition!.Theta = ToServerTheta(_currentTheta);
        _currentState.Velocity!.Omega = rotationStep * 1000.0 / _movementConfig.MovementUpdateInterval;

        _currentVisualization.AgvPosition!.Theta = ToServerTheta(_currentTheta);
        _currentVisualization.Velocity!.Omega = _currentState.Velocity.Omega;

        return true;
    }

    private void ConfigureMovementPlan(Node node, Edge? orderEdge)
    {
        var dx = node.NodePosition!.X - _currentX;
        var dy = node.NodePosition.Y - _currentY;
        var travelTheta = NormalizeAngle(Math.Atan2(dy, dx));
        var nodeTheta = node.NodePosition?.Theta.HasValue == true
            ? NormalizeAngle(node.NodePosition!.Theta!.Value)
            : (double?)null;
        var edgeTheta = orderEdge?.Orientation.HasValue == true
            ? NormalizeAngle(orderEdge.Orientation!.Value)
            : (double?)null;
        var edgeOrientationType = orderEdge?.OrientationType?.Trim();

        _arrivalTheta = nodeTheta;
        if (_arrivalTheta == null &&
            edgeTheta.HasValue &&
            string.Equals(edgeOrientationType, "GLOBAL", StringComparison.OrdinalIgnoreCase))
        {
            _arrivalTheta = edgeTheta.Value;
        }

        if (edgeTheta.HasValue &&
            string.Equals(edgeOrientationType, "GLOBAL", StringComparison.OrdinalIgnoreCase) &&
            TryResolveHeadingPlan(edgeTheta.Value, travelTheta, out var reverseFromEdge))
        {
            _targetTheta = edgeTheta.Value;
            _isReversing = reverseFromEdge;
            return;
        }

        if (nodeTheta.HasValue && TryResolveHeadingPlan(nodeTheta.Value, travelTheta, out var reverseFromNode))
        {
            _targetTheta = nodeTheta.Value;
            _isReversing = reverseFromNode;
            return;
        }

        if (edgeTheta.HasValue && TryResolveHeadingPlan(edgeTheta.Value, travelTheta, out var reverseFromOrientation))
        {
            _targetTheta = edgeTheta.Value;
            _isReversing = reverseFromOrientation;
            return;
        }

        var forwardHeading = travelTheta;
        var reverseHeading = NormalizeAngle(travelTheta + Math.PI);
        var forwardRotation = Math.Abs(NormalizeAngle(forwardHeading - _currentTheta));
        var reverseRotation = Math.Abs(NormalizeAngle(reverseHeading - _currentTheta));

        if (reverseRotation + 0.05 < forwardRotation)
        {
            _targetTheta = reverseHeading;
            _isReversing = true;
            return;
        }

        _targetTheta = forwardHeading;
        _isReversing = false;
    }

    private bool TryResolveHeadingPlan(double desiredHeading, double travelTheta, out bool reverse)
    {
        var normalizedDesiredHeading = NormalizeAngle(desiredHeading);
        var reverseHeading = NormalizeAngle(travelTheta + Math.PI);

        if (Math.Abs(NormalizeAngle(normalizedDesiredHeading - travelTheta)) <= MovementHeadingAlignmentTolerance)
        {
            reverse = false;
            return true;
        }

        if (Math.Abs(NormalizeAngle(normalizedDesiredHeading - reverseHeading)) <= MovementHeadingAlignmentTolerance)
        {
            reverse = true;
            return true;
        }

        reverse = false;
        return false;
    }

    private bool IsMovementBlocked(double nextX, double nextY, bool isRotating)
    {
        if (_movementBlockResolver == null) return false;

        var blockingAgv = _movementBlockResolver(
            _config.SerialNumber,
            _currentX,
            _currentY,
            nextX,
            nextY,
            _currentTheta,
            isRotating,
            _currentMapId);

        if (string.IsNullOrEmpty(blockingAgv))
        {
            if (!string.IsNullOrEmpty(_currentMovementBlocker))
            {
                _logger.LogInformation("{Serial} resumed after the path cleared", _config.SerialNumber);
                _currentMovementBlocker = null;
            }
            return false;
        }

        _currentState.Driving = false;
        _currentSpeed = 0.0;
        ZeroStoppedVelocities();
        if (_currentMovementBlocker != blockingAgv)
            _logger.LogWarning("{Serial} stopped for {BlockingAgv}", _config.SerialNumber, blockingAgv);
        _currentMovementBlocker = blockingAgv;
        return true;
    }


    // Đi thẳng qua node trung gian nếu đường tiếp theo cho phép giữ hướng và tốc độ.
    private bool TrySetupFlyThrough(Node currentNode, double rotationTolerance)
    {
        if (_currentOrder == null) return false;
        if (_pauseLatched || _currentState.Paused || _currentState.Errors.Count > 0) return false;
        if (currentNode.Actions is { Count: > 0 }) return false;

        int nextIndex = _currentNodeIndex + 1;
        if (nextIndex < 0 || nextIndex >= _currentOrder.Nodes.Count) return false;
        var nextNode = _currentOrder.Nodes[nextIndex];
        if (!nextNode.Released || nextNode.NodePosition == null) return false;
        // Hướng vào (vị trí hiện tại == node hiện tại → dùng đoạn vừa đi qua để ước lượng).
        // Vì đã snap _currentX/_currentY về node, hướng vào = hướng từ prev node tới đây.
        var prevNode = _currentNodeIndex > 0 ? _currentOrder.Nodes[_currentNodeIndex - 1] : null;
        double inX = prevNode?.NodePosition?.X ?? (_currentX - Math.Cos(_currentTheta) * 0.001);
        double inY = prevNode?.NodePosition?.Y ?? (_currentY - Math.Sin(_currentTheta) * 0.001);
        double inDir = Math.Atan2(_currentY - inY, _currentX - inX);
        double outDir = Math.Atan2(nextNode.NodePosition.Y - _currentY, nextNode.NodePosition.X - _currentX);
        double corner = Math.Abs(NormalizeAngle(outDir - inDir));
        const double maxThroughCorner = 0.6; // ~34°
        if (corner > maxThroughCorner) return false;

        // Node yêu cầu heading đến khác hướng đi tiếp → phải dừng để xoay.
        if (_arrivalTheta.HasValue)
        {
            double needAtNode = Math.Abs(NormalizeAngle(_arrivalTheta.Value - outDir));
            double needAtNodeRev = Math.Abs(NormalizeAngle(_arrivalTheta.Value - NormalizeAngle(outDir + Math.PI)));
            if (Math.Min(needAtNode, needAtNodeRev) > rotationTolerance * 2) return false;
        }

        // Kiểm tra hướng chặng sau trước khi quyết định đi qua node.
        bool wasReversing = _isReversing;
        var nextEdge = FindOrderEdge(currentNode, nextNode);
        if (nextEdge == null) return false;
        double savedTarget = _targetTheta;
        double? savedArrival = _arrivalTheta;
        ConfigureMovementPlan(nextNode, nextEdge);
        bool wouldReverse = _isReversing;
        _targetTheta = savedTarget;
        _isReversing = wasReversing;
        _arrivalTheta = savedArrival;
        if (wouldReverse != wasReversing) return false;

        FinishEdgeActions();
        _currentNodeIndex = nextIndex;
        _prevNodeId = currentNode.NodeId ?? string.Empty;
        PrepareMovement(nextNode, nextEdge);
        _currentEdgeMaxSpeed = nextEdge?.MaxSpeed ?? 0.0;
        _isMoving = true;
        _currentState.Driving = true;
        SetEdgeActions(nextEdge, "RUNNING");
        return true;
    }

    // Dùng cùng đường cong và hướng xe khi xuất phát hoặc đi qua node trung gian.
    private void PrepareMovement(Node node, Edge? edge)
    {
        var position = node.NodePosition!;
        _targetX = position.X;
        _targetY = position.Y;
        _currentTrajectorySegmentIndex = 0;
        _activeTrajectoryPoints = null;
        if (edge?.Trajectory?.ControlPoints is { Count: > 0 } points)
        {
            // LIF gồm cả hai đầu mút, CurveUtils chỉ cần điểm điều khiển ở giữa.
            var handles = points.Count > 2 ? points.GetRange(1, points.Count - 2) : points;
            _activeTrajectoryPoints = CurveUtils.GenerateCurvePoints(_currentX, _currentY, _targetX, _targetY, handles, 50);
        }

        ConfigureMovementPlan(node, edge);
        var previousMapId = _currentMapId;
        _currentMapId = position.MapId;
        if (_currentState.AgvPosition != null) _currentState.AgvPosition.MapId = _currentMapId;
        if (_currentVisualization?.AgvPosition != null) _currentVisualization.AgvPosition.MapId = _currentMapId;
        if (!string.IsNullOrEmpty(previousMapId) && previousMapId != _currentMapId)
            _logger.LogInformation("{Serial} entered map {MapId} at {NodeId}", _config.SerialNumber, _currentMapId, node.NodeId);
    }

    // Cộng chiều dài các đoạn có thể đi qua liên tục để tính quãng đường phanh.
    private double ComputeDistanceToNextStop(double distanceToCurrentTarget)
    {
        if (_currentOrder == null) return distanceToCurrentTarget;
        double total = Math.Max(0.0, distanceToCurrentTarget);
        int idx = _currentNodeIndex;
        if (idx < 0 || idx >= _currentOrder.Nodes.Count) return total;

        var cur = _currentOrder.Nodes[idx];
        // Node hiện tại đang tới mà đã là điểm dừng → chỉ phanh tới đó.
        if (IsStopNode(idx, cur)) return total;

        // Cộng dồn các chặng bay qua liên tiếp cho tới điểm dừng.
        double fromX = _targetX;
        double fromY = _targetY;
        int j = idx;
        while (true)
        {
            int nxt = j + 1;
            if (nxt < 0 || nxt >= _currentOrder.Nodes.Count) break;
            var nj = _currentOrder.Nodes[nxt];
            if (nj.NodePosition == null || !nj.Released) break;
            double seg = Math.Sqrt(
                (nj.NodePosition.X - fromX) * (nj.NodePosition.X - fromX) +
                (nj.NodePosition.Y - fromY) * (nj.NodePosition.Y - fromY));
            total += seg;
            if (IsStopNode(nxt, nj)) break;
            fromX = nj.NodePosition.X;
            fromY = nj.NodePosition.Y;
            j = nxt;
            // Chặn vòng lặp vô hạn với order rất dài — nhìn trước tối đa 20 node là đủ mượt.
            if (nxt - idx > 20) break;
        }
        return total;
    }

    private bool IsStopNode(int nodeIndex, Node node)
    {
        if (_currentOrder == null) return true;
        if (nodeIndex >= _currentOrder.Nodes.Count - 1) return true; // node cuối
        if (node.Actions is { Count: > 0 }) return true;
        int nxt = nodeIndex + 1;
        if (nxt < 0 || nxt >= _currentOrder.Nodes.Count) return true;
        var nextNode = _currentOrder.Nodes[nxt];
        if (!nextNode.Released || nextNode.NodePosition == null) return true;
        // Rẽ gấp → dừng để xoay tại chỗ an toàn.
        double curX = node.NodePosition?.X ?? _targetX;
        double curY = node.NodePosition?.Y ?? _targetY;
        var prevNode = nodeIndex > 0 ? _currentOrder.Nodes[nodeIndex - 1] : null;
        double inX = prevNode?.NodePosition?.X ?? (curX - Math.Cos(_currentTheta) * 1.0);
        double inY = prevNode?.NodePosition?.Y ?? (curY - Math.Sin(_currentTheta) * 1.0);
        double inDir = Math.Atan2(curY - inY, curX - inX);
        double outDir = Math.Atan2(nextNode.NodePosition.Y - curY, nextNode.NodePosition.X - curX);
        if (Math.Abs(NormalizeAngle(outDir - inDir)) > 0.6) return true;
        // Kiểm tra hướng đến đã tính cho node hiện tại và hướng yêu cầu ở node tiếp theo.
        double? requiredTheta = nodeIndex == _currentNodeIndex
            ? _arrivalTheta
            : node.NodePosition?.Theta;
        if (requiredTheta.HasValue)
        {
            double need = Math.Abs(NormalizeAngle(requiredTheta.Value - outDir));
            double needRev = Math.Abs(NormalizeAngle(requiredTheta.Value - NormalizeAngle(outDir + Math.PI)));
            if (Math.Min(need, needRev) > 0.1) return true;
        }
        return false;
    }


    private static double NormalizeAngle(double angle)
    {
        while (angle > Math.PI) angle -= 2 * Math.PI;
        while (angle < -Math.PI) angle += 2 * Math.PI;
        return angle;
    }

    private double ToServerTheta(double radians) => NormalizeAngle(radians);
}
