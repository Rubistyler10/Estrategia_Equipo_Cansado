using System;
using System.Collections.Generic;
using UnityEngine;

public class WeightedSelector : BehaviourTask
{
    public readonly struct WeightedTask
    {
        public readonly BehaviourTask task;
        public readonly Blackboard.ObjectiveTypes objective;
        public readonly float weight;

        public WeightedTask(BehaviourTask task, Blackboard.ObjectiveTypes objective)
        {
            this.task = task;
            this.objective = objective;
            weight = -1f;
        }

        public WeightedTask(
            BehaviourTask task,
            Blackboard.ObjectiveTypes objective,
            float weight)
        {
            this.task = task;
            this.objective = objective;
            this.weight = weight;
        }
    }

    private readonly WeightedTask[] weightedTasks;
    private readonly Func<Blackboard.ObjectiveTypes, float> weightProvider;

    public WeightedSelector(params WeightedTask[] tasks)
    {
        weightedTasks = tasks;
        weightProvider = null;
        children = new BehaviourTask[tasks.Length];
        for (int i = 0; i < tasks.Length; i++)
            children[i] = tasks[i].task;
    }

    public WeightedSelector(
        Func<Blackboard.ObjectiveTypes, float> weightProvider,
        params WeightedTask[] tasks)
    {
        weightedTasks = tasks;
        this.weightProvider = weightProvider;
        children = new BehaviourTask[tasks.Length];
        for (int i = 0; i < tasks.Length; i++)
            children[i] = tasks[i].task;
    }

    private float GetWeight(WeightedTask candidate)
    {
        if (candidate.weight >= 0f)
            return Mathf.Max(0f, candidate.weight);
        if (weightProvider != null)
            return Mathf.Max(0f, weightProvider(candidate.objective));
        return Mathf.Max(0f, blackboard == null
            ? 1f
            : blackboard.GetObjectiveWeight(candidate.objective));
    }

    internal static int ChooseWeightedIndex(
        IList<int> remaining,
        IReadOnlyList<WeightedTask> tasks,
        Func<WeightedTask, float> weightProvider)
    {
        float totalWeight = 0f;
        for (int i = 0; i < remaining.Count; i++)
        {
            WeightedTask candidate = tasks[remaining[i]];
            if (candidate.task != null)
                totalWeight += weightProvider(candidate);
        }

        if (totalWeight <= 0f)
            return remaining.Count - 1;

        float roll = UnityEngine.Random.value * totalWeight;
        float accumulated = 0f;
        for (int i = 0; i < remaining.Count; i++)
        {
            WeightedTask candidate = tasks[remaining[i]];
            if (candidate.task == null)
                continue;
            accumulated += weightProvider(candidate);
            if (roll <= accumulated)
                return i;
        }

        return remaining.Count - 1;
    }

    public override TerminationType Run()
    {
        if (weightedTasks == null || weightedTasks.Length == 0)
            return TerminationType.FAILURE;

        List<int> remaining = new List<int>(weightedTasks.Length);
        for (int i = 0; i < weightedTasks.Length; i++)
            remaining.Add(i);

        while (remaining.Count > 0)
        {
            int chosenListIndex = ChooseWeightedIndex(
                remaining,
                weightedTasks,
                GetWeight);
            WeightedTask selected = weightedTasks[remaining[chosenListIndex]];
            remaining.RemoveAt(chosenListIndex);
            if (selected.task == null)
                continue;
            if (selected.task.Run() == TerminationType.SUCCESS)
                return TerminationType.SUCCESS;
        }

        return TerminationType.FAILURE;
    }
}