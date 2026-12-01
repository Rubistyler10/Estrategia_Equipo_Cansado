
using UnityEngine;
using System.Collections.Generic;

public class GridNode
{
    public Vector3 worldPosition;
    public bool isWalkable;

    public TerrainType terrainType;
    public bool isOccupied;
    public GameObject occupant;

    public int gridX;
    public int gridZ;

    public List<GridNode> neighbors = new List<GridNode>();

    // Coste acumulado desde el nodo inicial en la busqueda de Dijkstra.
    public float gCost;

    // Nodo desde el que hemos llegado.
    public GridNode parent;

    public GridNode(Vector3 position, bool walkable, int x, int z)
    {
        worldPosition = position;
        isWalkable = walkable;

        terrainType = TerrainType.Plain;
        isOccupied = false;
        occupant = null;


        gridX = x;
        gridZ = z;

        gCost = float.PositiveInfinity;
        parent = null;
    }
}
